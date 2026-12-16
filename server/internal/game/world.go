// Package game holds the authoritative in-memory world state and the fixed-tick
// simulation. It has no knowledge of networking or persistence.
package game

import (
	"math"
	"sync"

	"github.com/deathborn/server/internal/skills"
	"github.com/deathborn/server/internal/worldmap"
)

// defaultSpeed is walk speed in pixels/second.
const defaultSpeed = 120.0
const runSpeed = 195.0

// World is the authoritative set of players and their positions. All access is
// guarded by a mutex so client read goroutines and the tick loop are safe.
type World struct {
	mu        sync.RWMutex
	players   map[int64]*player
	speed     float64
	runSpeed  float64
	terrain   *worldmap.Map
	zones     *ZoneIndex
	bossMgr   *bossManager
	mobMgr    *mobManager
	nodes     map[int64]*resourceNode
	nodeClock float64
	stations  []worldmap.StationPoint // town forge; nil means ask the terrain
	housing   *HousingIndex
	drops     *WorldDropIndex
	houseRev  uint64
	dropRev   uint64
}

func NewWorld(terrain *worldmap.Map) *World {
	return &World{
		players:  make(map[int64]*player),
		speed:    defaultSpeed,
		runSpeed: runSpeed,
		terrain:  terrain,
		zones:    NewZoneIndex(terrain),
		bossMgr:  newBossManager(),
		mobMgr:   newMobManager(),
		housing:  NewHousingIndex(),
		nodes:    buildResourceNodes(terrain),
		stations: terrain.ForgeStations(),
	}
}

func (w *World) worldScale() float64 {
	if w.terrain == nil {
		return 1
	}
	return w.terrain.TileSize / 16.0
}

// PlayerVitals are restored combat resources for spawn / welcome.
type PlayerVitals struct {
	Hp         float64
	HpMax      float64
	Stamina    float64
	Mana       float64
	HasHp      bool
	HasStamina bool
	HasMana    bool
}

// AddPlayer inserts a player at a position (e.g. on connect/spawn).
func (w *World) AddPlayer(id int64, name, race string, appearance PlayerAppearance, x, y float64, skillXP skills.Set, totalXp int64, inventory []InventoryItem, headCosmetic string, vitals PlayerVitals) {
	w.mu.Lock()
	defer w.mu.Unlock()
	if skillXP == nil {
		skillXP = skills.NewSet()
	}
	hpLevel := skillXP.Level(skills.Hitpoints)
	hpMax := skills.HitpointsMax(hpLevel)
	hp := hpMax
	if vitals.HasHp {
		hp = vitals.Hp
		if hp < 0 {
			hp = 0
		}
		if hp > hpMax {
			hp = hpMax
		}
	}
	stamina := 100.0
	if vitals.HasStamina {
		stamina = clampResource(vitals.Stamina, 100)
	}
	mana := 100.0
	if vitals.HasMana {
		mana = clampResource(vitals.Mana, 100)
	}
	p := &player{
		id: id, name: name, race: race, appearance: appearance, x: x, y: y,
		hp: hp, hpMax: hpMax,
		stamina: stamina, mana: mana,
		skills: skillXP, totalXp: totalXp,
		inventory:    append([]InventoryItem(nil), inventory...),
		headCosmetic: headCosmetic,
	}
	syncPlayerCosmeticInventory(p)
	w.players[id] = p
}

func clampResource(v, max float64) float64 {
	if v < 0 {
		return 0
	}
	if v > max {
		return max
	}
	return v
}

// IsDead reports whether a player has died and is still in the world.
func (w *World) IsDead(id int64) bool {
	w.mu.RLock()
	defer w.mu.RUnlock()
	p, ok := w.players[id]
	return ok && p.dead
}

// ClaimDeath gives the caller exclusive responsibility for handling a death.
// It succeeds once per death and returns the position and facing for the death
// broadcast. Later or concurrent callers get ok == false.
func (w *World) ClaimDeath(id int64) (x, y, dirX, dirY float64, ok bool) {
	w.mu.Lock()
	defer w.mu.Unlock()
	p, found := w.players[id]
	if !found || !p.dead || p.deathClaimed {
		return 0, 0, 0, 0, false
	}
	p.deathClaimed = true
	dirX, dirY = p.dirX, p.dirY
	if dirX == 0 && dirY == 0 {
		dirY = 1
	}
	return p.x, p.y, dirX, dirY, true
}

// RemovePlayer removes a player (e.g. on disconnect or death).
func (w *World) RemovePlayer(id int64) {
	w.mu.Lock()
	defer w.mu.Unlock()
	delete(w.players, id)
}

// SetInput records a player's desired movement direction and run state.
func (w *World) SetInput(id int64, dirX, dirY float64, running bool) {
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.players[id]
	if !ok || p.dead {
		return
	}
	if l := math.Hypot(dirX, dirY); l > 1 {
		dirX /= l
		dirY /= l
	}
	p.dirX, p.dirY = dirX, dirY
	p.running = running && (dirX != 0 || dirY != 0)
}

// Step advances the simulation by dt seconds. Returns heal-over-time events.
func (w *World) Step(dt float64) []HealEvent {
	w.mu.Lock()
	defer w.mu.Unlock()

	var heals []HealEvent
	for _, p := range w.players {
		if p.dead {
			continue
		}
		p.tickHouseTransitionCooldown(dt)
		dx := p.dirX * w.speed * dt
		dy := p.dirY * w.speed * dt
		if p.running {
			dx = p.dirX * w.runSpeed * dt
			dy = p.dirY * w.runSpeed * dt
		}
		if p.insideHouseID > 0 && w.housing != nil {
			nx := p.x + dx
			ny := p.y + dy
			if plot := w.housing.byID[p.insideHouseID]; plot != nil {
				p.x, p.y = resolveInteriorMove(p.x, p.y, nx, ny, plot.centerX, plot.centerY)
			} else {
				p.x, p.y = nx, ny
			}
		} else if w.terrain != nil {
			fromX, fromY := p.x, p.y
			p.x, p.y = w.terrain.ResolveMove(p.x, p.y, dx, dy)
			if w.housing != nil {
				p.x, p.y = w.housing.ResolveAgainstHouses(fromX, fromY, p.x, p.y)
			}
		} else {
			p.x += dx
			p.y += dy
		}
		if p.insideHouseID > 0 && w.housing != nil {
			if plot := w.housing.byID[p.insideHouseID]; plot != nil {
				tryAutoExitHouse(p, plot)
			}
		}

		if p.hot == nil {
			continue
		}
		p.hot.accum += dt
		for p.hot.accum >= p.hot.interval && p.hot.ticksLeft > 0 {
			p.hot.accum -= p.hot.interval
			p.hot.ticksLeft--
			p.hp += float64(p.hot.perTick)
			if p.hp > p.hpMax {
				p.hp = p.hpMax
			}
			heals = append(heals, HealEvent{
				PlayerID: p.id,
				Amount:   p.hot.perTick,
				Ability:  p.hot.ability,
				Hp:       p.hp,
				HpMax:    p.hpMax,
			})
		}
		if p.hot.ticksLeft <= 0 {
			p.hot = nil
		}
	}
	return heals
}

// TickBuffs advances buff timers. Call once per simulation tick after Step.
func (w *World) TickBuffs(dt float64) []BuffEvent {
	return w.tickPlayerBuffs(dt)
}

// AdoptDashStart moves a player to the point their client dashed from, when that
// point is within maxDrift of the server position and walkable. Without this the
// server dash starts from a few pixels behind the client and the landing spot
// differs, which shows up as the player sliding back after the charge.
func (w *World) AdoptDashStart(id int64, x, y, maxDrift float64) bool {
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.players[id]
	if !ok || p.dead || p.insideHouseID > 0 {
		return false
	}
	if math.Hypot(p.x-x, p.y-y) > maxDrift || !w.CanWalk(x, y) {
		return false
	}
	p.x, p.y = x, y
	return true
}

// DashPlayer moves a player forward along dir, respecting terrain collision.
func (w *World) DashPlayer(id int64, dirX, dirY, distance float64) (newX, newY float64, ok bool) {
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.players[id]
	if !ok || p.dead {
		return 0, 0, false
	}
	if l := math.Hypot(dirX, dirY); l > 0.01 {
		dirX /= l
		dirY /= l
	} else {
		dirX, dirY = 0, 1
	}
	dx := dirX * distance
	dy := dirY * distance
	if p.insideHouseID > 0 && w.housing != nil {
		nx := p.x + dx
		ny := p.y + dy
		if plot := w.housing.byID[p.insideHouseID]; plot != nil {
			p.x, p.y = resolveInteriorMove(p.x, p.y, nx, ny, plot.centerX, plot.centerY)
		} else {
			p.x, p.y = nx, ny
		}
	} else if w.terrain != nil {
		fromX, fromY := p.x, p.y
		p.x, p.y = w.terrain.ResolveMove(p.x, p.y, dx, dy)
		if w.housing != nil {
			p.x, p.y = w.housing.ResolveAgainstHouses(fromX, fromY, p.x, p.y)
		}
	} else {
		p.x += dx
		p.y += dy
	}
	return p.x, p.y, true
}

// Snapshot returns a copy of all player states for broadcasting.
func (w *World) Snapshot() []PlayerState {
	w.mu.RLock()
	defer w.mu.RUnlock()
	out := make([]PlayerState, 0, len(w.players))
	for _, p := range w.players {
		if p.dead {
			continue
		}
		out = append(out, PlayerState{
			ID: p.id, Name: p.name, X: p.x, Y: p.y,
			Hp: p.hp, HpMax: p.hpMax,
			InsideHouseID: p.insideHouseID,
			HeadCosmetic:  p.headCosmetic,
			Race:          p.race,
			Appearance:    p.appearance,
		})
	}
	return out
}

// DefaultSpawn returns the preferred starter position on walkable land.
func (w *World) DefaultSpawn() (float64, float64) {
	if w.terrain != nil {
		return w.terrain.DefaultSpawnX, w.terrain.DefaultSpawnY
	}
	return 0, 0
}

// CanWalk reports whether a player-sized circle may stand at (x,y).
func (w *World) CanWalk(x, y float64) bool {
	if w.terrain == nil {
		return true
	}
	return w.terrain.CanWalk(x, y, 12)
}

// StartBandageHoT begins bandage healing over time. Returns false if already active.
func (w *World) StartBandageHoT(playerID int64) bool {
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.players[playerID]
	if !ok || p.hot != nil {
		return false
	}
	p.hot = &healOverTime{
		ability:   "bandage",
		interval:  BandageHoTInterval(),
		perTick:   BandageHoTPerTick(),
		ticksLeft: BandageHoTTicks(),
	}
	return true
}

// ValidateAbilityHit checks attacker/target distance for a reported hit.
func (w *World) ValidateAbilityHit(attackerID, targetID int64, ability string) bool {
	maxR := MaxHitRange(ability)
	if maxR <= 0 {
		return false
	}
	w.mu.RLock()
	defer w.mu.RUnlock()
	a, okA := w.players[attackerID]
	t, okT := w.players[targetID]
	if !okA || !okT {
		return false
	}
	dx := a.x - t.x
	dy := a.y - t.y
	return dx*dx+dy*dy <= maxR*maxR
}

// ApplyDamage reduces a player's HP by damage. Returns the new HP values and whether they just died.
func (w *World) ApplyDamage(targetID int64, damage int) (hp, hpMax float64, justDied bool, ok bool) {
	if damage <= 0 {
		return 0, 0, false, false
	}
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.players[targetID]
	if !ok || p.dead {
		return 0, 0, false, false
	}
	p.hp -= float64(damage)
	if p.hp <= 0 {
		p.hp = 0
		if !p.dead {
			p.dead = true
			justDied = true
		}
	}
	return p.hp, p.hpMax, justDied, true
}

// ApplyHeal increases a player's HP up to their maximum.
func (w *World) ApplyHeal(playerID int64, amount int) (hp, hpMax float64, ok bool) {
	if amount <= 0 {
		return 0, 0, false
	}
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.players[playerID]
	if !ok {
		return 0, 0, false
	}
	p.hp += float64(amount)
	if p.hp > p.hpMax {
		p.hp = p.hpMax
	}
	return p.hp, p.hpMax, true
}

// PlayerName returns a player's display name.
func (w *World) PlayerName(id int64) (string, bool) {
	w.mu.RLock()
	defer w.mu.RUnlock()
	p, ok := w.players[id]
	if !ok {
		return "", false
	}
	return p.name, true
}

// Position returns a player's current position, if present.
func (w *World) Position(id int64) (x, y float64, ok bool) {
	w.mu.RLock()
	defer w.mu.RUnlock()
	p, ok := w.players[id]
	if !ok || p.dead {
		return 0, 0, false
	}
	return p.x, p.y, true
}

// PlayerHP returns current HP values for a player.
func (w *World) PlayerHP(id int64) (hp, hpMax float64, ok bool) {
	w.mu.RLock()
	defer w.mu.RUnlock()
	p, ok := w.players[id]
	if !ok {
		return 0, 0, false
	}
	return p.hp, p.hpMax, true
}

// SetClientVitals stores client-reported stamina/mana for persistence on logout.
func (w *World) SetClientVitals(id int64, stamina, mana float64) {
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.players[id]
	if !ok || p.dead {
		return
	}
	p.stamina = clampResource(stamina, 100)
	p.mana = clampResource(mana, 100)
}

// VitalsForSave returns current combat resources for DB persistence.
func (w *World) VitalsForSave(id int64) (hp, stamina, mana float64, ok bool) {
	w.mu.RLock()
	defer w.mu.RUnlock()
	p, ok := w.players[id]
	if !ok {
		return 0, 0, 0, false
	}
	return p.hp, p.stamina, p.mana, true
}
func (w *World) PvPAllowedBetween(attackerID, targetID int64) bool {
	w.mu.RLock()
	defer w.mu.RUnlock()
	if w.bossMgr != nil && w.bossMgr.eventActive {
		return false
	}
	a, okA := w.players[attackerID]
	t, okT := w.players[targetID]
	if !okA || !okT {
		return true
	}
	if w.housing != nil && !w.housing.PvPAllowedBetween(a.x, a.y, t.x, t.y) {
		return false
	}
	if w.zones == nil {
		return true
	}
	return w.zones.PvPAllowedBetween(a.x, a.y, t.x, t.y)
}
