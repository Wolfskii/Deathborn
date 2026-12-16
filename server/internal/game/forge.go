package game

import (
	"fmt"
	"math"

	"github.com/deathborn/server/internal/skills"
	"github.com/deathborn/server/internal/worldmap"
)

// The town forge (worldmap.ForgeStations): smelt ore at the furnace, forge
// bars into swords at the anvil. Both train smithing. Smelting reuses the
// ore -> bar recipes in cookRecipes, which a homestead kitchen can also run.

// ForgeActionRange is how far a player can stand from a station's anchor.
const ForgeActionRange = 48.0

type forgeRecipe struct {
	result   string
	name     string
	bar      string
	bars     int
	minLevel int
	xp       int64
}

// forgeRecipes is keyed by the bar the player hands to the anvil.
var forgeRecipes = map[string]forgeRecipe{
	"copper_bar": {result: "copper_sword", name: "Copper Sword", bar: "copper_bar", bars: 2, minLevel: 1, xp: 60},
	"iron_bar":   {result: "iron_sword", name: "Iron Sword", bar: "iron_bar", bars: 3, minLevel: 20, xp: 160},
}

// swordStrikeBonus is extra damage on sword strikes (the slash ability) for
// carrying a forged sword. Only the best sword in the bag counts.
var swordStrikeBonus = map[string]int{
	"copper_sword": 2,
	"iron_sword":   4,
}

// IsSwordItem reports whether an item is a sword (one per stack).
func IsSwordItem(itemID string) bool {
	_, forged := swordStrikeBonus[itemID]
	return forged || itemID == "farm_sword"
}

// SmithActionResult is returned after smelting or forging at the town forge.
type SmithActionResult struct {
	Inventory    []InventoryItem
	ResultID     string
	ResultName   string
	Used         int // how many of the handed item were consumed
	Skill        string
	GrantedXP    int64
	Xp           int64
	Level        int
	LeveledUp    bool
	TotalXp      int64
	PlayerAction string
	DirX, DirY   float64
}

// StationInfo is a forge station as sent to clients.
type StationInfo struct {
	Kind string  `json:"kind"`
	X    float64 `json:"x"`
	Y    float64 `json:"y"`
}

// StationList returns the town furnace and anvil.
func (w *World) StationList() []StationInfo {
	var out []StationInfo
	for _, s := range w.forgeStations() {
		out = append(out, StationInfo{Kind: s.Kind, X: s.X, Y: s.Y})
	}
	return out
}

func (w *World) forgeStations() []worldmap.StationPoint {
	if w.stations != nil {
		return w.stations
	}
	return w.terrain.ForgeStations()
}

// ApplySmithAction smelts one ore at the furnace or forges bars at the anvil.
// itemID is what the player is holding; slot is where it sits in the bag.
func (w *World) ApplySmithAction(playerID int64, station, itemID string, slot int) (SmithActionResult, string, bool) {
	stations := w.forgeStations()

	w.mu.Lock()
	defer w.mu.Unlock()

	p, ok := w.players[playerID]
	if !ok || p.dead {
		return SmithActionResult{}, "You cannot do that right now.", false
	}
	if p.insideHouseID != 0 {
		return SmithActionResult{}, "Leave the house first.", false
	}
	var at *worldmap.StationPoint
	for i := range stations {
		s := &stations[i]
		if s.Kind == station && math.Hypot(p.x-s.X, p.y-s.Y) <= ForgeActionRange {
			at = s
			break
		}
	}
	if at == nil {
		return SmithActionResult{}, fmt.Sprintf("Stand next to the %s.", station), false
	}

	var result, name string
	var used, minLevel int
	var xp int64
	switch station {
	case worldmap.StationFurnace:
		recipe, ok := recipeForIngredient(itemID)
		if !ok || recipe.trainedSkill() != skills.Smithing {
			return SmithActionResult{}, "Hold ore to smelt it in the furnace.", false
		}
		result, name, used, minLevel, xp = recipe.result, recipe.name, 1, recipe.minLevel, recipe.xp
	case worldmap.StationAnvil:
		recipe, ok := forgeRecipes[itemID]
		if !ok {
			return SmithActionResult{}, "Hold metal bars to forge at the anvil.", false
		}
		result, name, used, minLevel, xp = recipe.result, recipe.name, recipe.bars, recipe.minLevel, recipe.xp
	default:
		return SmithActionResult{}, "Nothing to do there.", false
	}

	if p.skills == nil {
		p.skills = skills.NewSet()
	}
	if p.skills.Level(skills.Smithing) < minLevel {
		return SmithActionResult{}, fmt.Sprintf("Your smithing level is too low (need %d).", minLevel), false
	}
	slots, took := takeItemsFromSlots(itemsToSlots(p.inventory), itemID, used, slot)
	if !took {
		if used > 1 {
			return SmithActionResult{}, fmt.Sprintf("You need %d bars to forge a %s.", used, name), false
		}
		return SmithActionResult{}, "You do not have that.", false
	}
	made := InventoryItem{ItemID: result, Count: 1}
	if !inventoryHasRoom(slots, made) {
		return SmithActionResult{}, "Your bag is full.", false
	}
	slots = addItemToSlots(slots, made)
	p.inventory = slotsToItems(slots)

	newXp, level, leveled := p.skills.Grant(skills.Smithing, xp)
	p.totalXp = p.skills.TotalXP()
	action := "mine" // hammering on the anvil reads as the pickaxe swing
	if station == worldmap.StationFurnace {
		action = "cook"
	}
	dirX, dirY := cardinalToward(at.X-p.x, at.Y-p.y)
	return SmithActionResult{
		Inventory:    append([]InventoryItem(nil), p.inventory...),
		ResultID:     result,
		ResultName:   name,
		Used:         used,
		Skill:        skills.Smithing,
		GrantedXP:    xp,
		Xp:           newXp,
		Level:        level,
		LeveledUp:    leveled,
		TotalXp:      p.totalXp,
		PlayerAction: action,
		DirX:         dirX,
		DirY:         dirY,
	}, "", true
}

// SwordStrikeBonus is the extra slash damage from the best forged sword the
// player carries.
func (w *World) SwordStrikeBonus(playerID int64) int {
	w.mu.RLock()
	defer w.mu.RUnlock()
	p, ok := w.players[playerID]
	if !ok {
		return 0
	}
	best := 0
	for _, it := range p.inventory {
		if b := swordStrikeBonus[it.ItemID]; b > best && it.Count > 0 {
			best = b
		}
	}
	return best
}
