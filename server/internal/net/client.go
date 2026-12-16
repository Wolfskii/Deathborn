package net

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"math"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"github.com/deathborn/server/internal/auth"
	"github.com/deathborn/server/internal/db"
	"github.com/deathborn/server/internal/game"
	"github.com/deathborn/server/internal/protocol"
	"github.com/deathborn/server/internal/skills"
	"github.com/gorilla/websocket"
)

const (
	writeTimeout = 10 * time.Second
	sendBuffer   = 64
)

var upgrader = websocket.Upgrader{
	// The Godot client is not a browser; allow any origin. Tighten this if the
	// client is ever exported to the web.
	CheckOrigin: func(r *http.Request) bool { return true },
}

// Client is one connected player's socket plus session state.
type Client struct {
	hub  *Hub
	conn *websocket.Conn
	send chan []byte

	closed    chan struct{}
	closeOnce sync.Once

	accountID   int64
	characterID int64
	spawned     bool

	limits *limiterSet

	sessionOnce sync.Once
}

func (c *Client) markUnspawned() {
	c.spawned = false
}

// trySend queues a message without blocking. Returns false only if the buffer
// is full (a slow client), in which case the hub drops the connection.
func (c *Client) trySend(msg []byte) bool {
	select {
	case c.send <- msg:
		return true
	case <-c.closed:
		return true
	default:
		return false
	}
}

// safeSend queues a message, blocking until buffered or the client closes.
func (c *Client) safeSend(msg []byte) {
	select {
	case c.send <- msg:
	case <-c.closed:
	}
}

// close terminates the connection exactly once. The send channel is never
// closed, so concurrent senders can never panic.
func (c *Client) close() {
	c.closeOnce.Do(func() {
		close(c.closed)
		_ = c.conn.Close()
	})
}

// ServeWS authenticates the JWT from the query string, upgrades the connection,
// and either spawns the account's living character or asks the client to create
// one.
func ServeWS(hub *Hub, database *db.DB, secret string) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		clientProto, err := strconv.Atoi(strings.TrimSpace(r.URL.Query().Get("protocol")))
		if err != nil || clientProto <= 0 {
			if h := strings.TrimSpace(r.Header.Get(protocol.HeaderName)); h != "" {
				clientProto, err = strconv.Atoi(h)
			}
		}
		if err != nil || clientProto <= 0 {
			_, mismatch := protocol.CheckClient(0)
			protocol.WriteMismatch(w, mismatch)
			return
		}
		if ok, mismatch := protocol.CheckClient(clientProto); !ok {
			protocol.WriteMismatch(w, mismatch)
			return
		}

		accountID, err := auth.ParseToken(secret, r.URL.Query().Get("token"))
		if err != nil {
			http.Error(w, "unauthorized", http.StatusUnauthorized)
			return
		}

		conn, err := upgrader.Upgrade(w, r, nil)
		if err != nil {
			log.Printf("ws upgrade failed account_id=%d: %v", accountID, err)
			return // upgrader already wrote the response
		}

		conn.SetReadLimit(64 * 1024)

		c := &Client{
			hub:       hub,
			conn:      conn,
			send:      make(chan []byte, sendBuffer),
			closed:    make(chan struct{}),
			accountID: accountID,
			limits:    newLimiterSet(),
		}

		hub.register <- c
		log.Printf("ws connected account_id=%d", accountID)
		go c.writePump()
		go c.readPump(database)

		// Use a background context: the HTTP request context is cancelled once
		// this handler returns, but the connection lives on in the pumps.
		ctx := context.Background()
		if ch, err := database.GetActiveCharacter(ctx, accountID); err == nil {
			c.spawn(ch)
		} else {
			c.safeSend(encode("need_character", MessageData{Message: "create a character to enter the world"}))
		}
	}
}

// spawn adds the character to the world and tells the client it is in.
func (c *Client) spawn(ch db.Character) {
	c.characterID = ch.ID
	c.spawned = true
	x, y := ch.X, ch.Y
	if !c.hub.world.CanWalk(x, y) {
		x, y = c.hub.spawnXY()
	}
	ctx := context.Background()
	inv, err := c.hub.db.GetCharacterInventory(ctx, ch.ID)
	if err != nil || len(inv) == 0 {
		inv = db.StarterInventory()
		_ = c.hub.db.SaveCharacterInventory(ctx, ch.ID, inv)
	}
	gameInv := game.InventoryFromDB(inv)
	if !game.InventoryHasItem(gameInv, "fishing_rod") {
		next := game.AppendItems(gameInv, game.FishingStarterKit())
		if game.InventoryHasItem(next, "fishing_rod") {
			gameInv = next
			_ = c.hub.db.SaveCharacterInventory(ctx, ch.ID, game.InventoryToDB(gameInv))
		}
	}
	cosmetics, _ := c.hub.db.GetCharacterCosmetics(ctx, ch.ID)
	vitals := game.PlayerVitals{}
	if ch.Hp != nil {
		vitals.Hp = *ch.Hp
		vitals.HasHp = true
	}
	if ch.Stamina != nil {
		vitals.Stamina = *ch.Stamina
		vitals.HasStamina = true
	}
	if ch.Mana != nil {
		vitals.Mana = *ch.Mana
		vitals.HasMana = true
	}
	race, appearance, _ := validateCharacterAppearance(ch.Race, game.PlayerAppearance{})
	if len(ch.Appearance) > 0 && json.Unmarshal(ch.Appearance, &appearance) == nil {
		race, appearance, _ = validateCharacterAppearance(ch.Race, appearance)
	}
	c.hub.world.AddPlayer(ch.ID, ch.Name, race, appearance, x, y, dbSkillsToSet(ch.Skills), ch.TotalXP, gameInv, game.CosmeticsFromDB(cosmetics), vitals)
	log.Printf("character spawned account_id=%d character_id=%d name=%q pos=(%.0f,%.0f)",
		c.accountID, ch.ID, ch.Name, x, y)
	skillMap := map[string]int64{}
	if set, total, ok := c.hub.world.PlayerSkillsSnapshot(ch.ID); ok {
		for k, v := range set {
			skillMap[k] = v
		}
		ch.TotalXP = total
	}
	hp, hpMax, _ := c.hub.world.PlayerHP(ch.ID)
	stamina, mana := 100.0, 100.0
	if _, s, m, ok := c.hub.world.VitalsForSave(ch.ID); ok {
		stamina, mana = s, m
	}
	c.safeSend(encode("welcome", WelcomeData{
		CharacterID: ch.ID,
		X:           x,
		Y:           y,
		Name:        ch.Name,
		Race:        race,
		Appearance:  appearance,
		Skills:      skillMap,
		TotalXp:     ch.TotalXP,
		Inventory:   gameInv,
		Hp:          hp,
		HpMax:       hpMax,
		Stamina:     stamina,
		Mana:        mana,
		Nodes:       c.hub.world.NodeList(),
		Stations:    c.hub.world.StationList(),
		Zones:       c.hub.world.ZoneList(),
	}))
	if savedBuffs, err := c.hub.db.GetCharacterActiveBuffs(ctx, ch.ID); err == nil && len(savedBuffs) > 0 {
		restored := c.hub.world.RestorePlayerBuffs(ch.ID, dbBuffsToGame(savedBuffs))
		for _, ev := range restored {
			c.hub.Broadcast(BuildPlayerBuff(ev.PlayerID, ev.BuffID, ev.Remaining, ev.Duration, ev.MarkTargetID))
		}
	}
	c.hub.SetOnline(c.accountID, ch.ID)
	c.hub.syncFriendsToAccount(c.accountID)
}

func dbBuffsToGame(saved []db.SavedBuff) []game.SavedBuff {
	out := make([]game.SavedBuff, 0, len(saved))
	for _, s := range saved {
		out = append(out, game.SavedBuff{
			ID: s.ID, Remain: s.Remain, Duration: s.Duration, MarkTargetID: s.MarkTargetID,
		})
	}
	return out
}

func gameBuffsToDB(saved []game.SavedBuff) []db.SavedBuff {
	out := make([]db.SavedBuff, 0, len(saved))
	for _, s := range saved {
		out = append(out, db.SavedBuff{
			ID: s.ID, Remain: s.Remain, Duration: s.Duration, MarkTargetID: s.MarkTargetID,
		})
	}
	return out
}

func dbSkillsToSet(m map[string]int64) skills.Set {
	set := skills.NewSet()
	for k, v := range m {
		set[k] = v
	}
	return set
}

func dbFurnitureToDB(items []game.FurnitureItem) []db.FurnitureItem {
	out := make([]db.FurnitureItem, 0, len(items))
	for _, f := range items {
		out = append(out, db.FurnitureItem{Type: f.Type, X: f.X, Y: f.Y})
	}
	return out
}

func (c *Client) persistSpawnedState(database *db.DB) {
	if !c.spawned {
		return
	}
	ctx := context.Background()
	if x, y, ok := c.hub.world.Position(c.characterID); ok {
		_ = database.SaveCharacterPosition(ctx, c.characterID, x, y)
		if skillSet, total, ok := c.hub.world.SkillsForSave(c.characterID); ok {
			m := map[string]int64{}
			for k, v := range skillSet {
				m[k] = v
			}
			_ = database.SaveCharacterSkills(ctx, c.characterID, m, total)
		}
		if inv, ok := c.hub.world.PlayerInventory(c.characterID); ok {
			_ = database.SaveCharacterInventory(ctx, c.characterID, game.InventoryToDB(inv))
		}
		if hp, stamina, mana, ok := c.hub.world.VitalsForSave(c.characterID); ok {
			_ = database.SaveCharacterVitals(ctx, c.characterID, hp, stamina, mana)
		}
		cosmetics := db.EquippedCosmetics{}
		if head := c.hub.world.HeadCosmetic(c.characterID); head != "" {
			cosmetics[game.CosmeticSlotHead] = head
		}
		_ = database.SaveCharacterCosmetics(ctx, c.characterID, cosmetics)
		_ = database.SaveCharacterActiveBuffs(ctx, c.characterID, gameBuffsToDB(c.hub.world.BuffsForSave(c.characterID)))
		c.hub.PersistDirtyFarms()
		log.Printf("saved account_id=%d character_id=%d pos=(%.0f,%.0f)",
			c.accountID, c.characterID, x, y)
		return
	}
	log.Printf("saved account_id=%d character_id=%d (no position)", c.accountID, c.characterID)
}

func (c *Client) endSession(database *db.DB, unregister bool) {
	c.sessionOnce.Do(func() {
		if c.spawned {
			// Died just before disconnecting: record the death instead of saving
			// a living character. HandlePlayerDeath is a no-op if already claimed.
			if c.hub.world.IsDead(c.characterID) {
				c.hub.HandlePlayerDeath(database, c.characterID, 0)
			} else {
				c.persistSpawnedState(database)
			}
			c.hub.world.RemovePlayer(c.characterID)
			c.hub.ClearOnline(c.accountID)
		} else {
			log.Printf("ws disconnected account_id=%d (no character)", c.accountID)
		}
		if unregister && !c.hub.shuttingDown {
			select {
			case c.hub.unregister <- c:
			default:
			}
		}
	})
}

func (c *Client) readPump(database *db.DB) {
	defer func() {
		c.endSession(database, true)
		c.close()
	}()

	for {
		_, raw, err := c.conn.ReadMessage()
		if err != nil {
			return
		}

		var env Envelope
		if json.Unmarshal(raw, &env) != nil {
			continue
		}
		if !c.limits.allow(env.Type, time.Now()) {
			if env.Type == "chat_message" || env.Type == "pm_send" {
				c.safeSend(encode("error", MessageData{Message: "You are sending messages too fast."}))
			}
			continue
		}

		switch env.Type {
		case "input":
			if !c.spawned {
				continue
			}
			var d InputData
			if json.Unmarshal(env.Data, &d) == nil {
				c.hub.world.SetInput(c.characterID, d.DirX, d.DirY, d.Running)
				if d.Stamina != nil || d.Mana != nil {
					_, stamina, mana, ok := c.hub.world.VitalsForSave(c.characterID)
					if ok {
						if d.Stamina != nil {
							stamina = *d.Stamina
						}
						if d.Mana != nil {
							mana = *d.Mana
						}
						c.hub.world.SetClientVitals(c.characterID, stamina, mana)
					}
				}
			}

		case "create_character":
			if c.spawned {
				continue
			}
			var d CreateCharacterData
			if json.Unmarshal(env.Data, &d) != nil {
				continue
			}
			name := strings.TrimSpace(d.Name)
			if name == "" || len(name) > 24 {
				c.safeSend(encode("error", MessageData{Message: "name must be 1-24 characters"}))
				continue
			}
			race, appearance, ok := validateCharacterAppearance(d.Race, d.Appearance)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: "invalid character appearance"}))
				continue
			}
			appearanceJSON, _ := json.Marshal(appearance)
			sx, sy := c.hub.spawnXY()
			candidate := name
			var ch db.Character
			var err error
			for suffix := 1; suffix <= 99; suffix++ {
				ch, err = database.CreateCharacter(context.Background(), c.accountID, candidate, race, appearanceJSON, sx, sy)
				if !errors.Is(err, db.ErrNameTaken) {
					break
				}
				candidate = nameWithSuffix(name, suffix+1)
			}
			if err != nil {
				log.Printf("character create failed account_id=%d name=%q: %v", c.accountID, name, err)
				c.safeSend(encode("error", MessageData{Message: "could not create character"}))
				continue
			}
			ctx := context.Background()
			if removed, err := database.DeleteHousesForDeadCharactersWithKeys(ctx, c.accountID); err == nil {
				for _, houseID := range removed {
					if state, ok := c.hub.world.RemoveHouseByID(houseID); ok {
						c.hub.Broadcast(BuildHouseRemoved(state.ID, state.OwnerID))
					}
				}
			}
			_ = database.InitCharacterInventory(ctx, ch.ID)
			log.Printf("character created account_id=%d character_id=%d name=%q", c.accountID, ch.ID, ch.Name)
			c.spawn(ch)

		case "interact":
			if !c.spawned {
				continue
			}
			var d InteractData
			if json.Unmarshal(env.Data, &d) != nil || d.TargetID == "" {
				continue
			}
			log.Printf("interact account_id=%d character_id=%d target=%q", c.accountID, c.characterID, d.TargetID)
			// Interact only animates. Gathering XP comes from the gather message,
			// which the server validates against a real resource node.
			c.hub.Broadcast(BuildPlayerAction(c.characterID, "interact", 0, 0, d.TargetID))

		case "gather":
			if !c.spawned {
				continue
			}
			var d GatherSendData
			if json.Unmarshal(env.Data, &d) != nil || d.NodeID == 0 {
				continue
			}
			res, msg, ok := c.hub.world.ApplyGather(c.characterID, d.NodeID)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			c.hub.Broadcast(BuildNodeState(d.NodeID, true))
			if res.PlayerAction != "" {
				c.hub.Broadcast(BuildPlayerAction(c.characterID, res.PlayerAction, res.DirX, res.DirY, ""))
			}
			c.safeSend(BuildGatherResult(res))
			c.safeSend(BuildInventory(res.Inventory))
			c.sendSkillXpGain(c.characterID, res.Grant.SkillID, res.Grant.Xp, res.Grant)
			_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(res.Inventory))

		case "player_action":
			if !c.spawned {
				continue
			}
			var d PlayerActionSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Action == "" {
				continue
			}
			dirX, dirY := normalizeDir(d.DirX, d.DirY)
			dirX, dirY = cardinalDir(dirX, dirY)
			c.hub.Broadcast(BuildPlayerAction(c.characterID, d.Action, dirX, dirY, d.TargetID))

		case "cast_fireball":
			if !c.spawned {
				continue
			}
			var d CastFireballData
			if json.Unmarshal(env.Data, &d) != nil {
				continue
			}
			c.broadcastProjectileCast(c.characterID, "fireball", d.DirX, d.DirY)

		case "cast_spell":
			if !c.spawned {
				continue
			}
			var d CastSpellData
			if json.Unmarshal(env.Data, &d) != nil || d.SpellID == "" {
				continue
			}
			dirX, dirY := normalizeDir(d.DirX, d.DirY)
			switch d.SpellID {
			case "fireball", "ice_shard", "poison_bolt":
				c.broadcastProjectileCast(c.characterID, d.SpellID, dirX, dirY)
			case "arc_bolt":
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "cast_arc_bolt", dirX, dirY, ""))
			case "blood_bolt":
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "cast_blood_bolt", dirX, dirY, ""))
			case "poison_cloud":
				x, y, ok := c.hub.world.Position(c.characterID)
				if !ok {
					continue
				}
				c.hub.Broadcast(encode("spell_effect_spawn", SpellEffectSpawnData{
					OwnerID: c.characterID,
					SpellID: d.SpellID,
					X:       x,
					Y:       y,
					DirX:    dirX,
					DirY:    dirY,
				}))
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "cast_poison_cloud", dirX, dirY, ""))
			case "hunter_mark":
				markTarget := c.hub.world.NearestEnemyInCone(c.characterID, dirX, dirY, game.AbilityHitRange("hunter_mark"), 0.25)
				if markTarget <= 0 {
					continue
				}
				ev, ok := c.hub.world.ApplyPlayerBuff(c.characterID, game.BuffHunterMark, markTarget)
				if !ok {
					continue
				}
				c.hub.Broadcast(BuildPlayerBuff(ev.PlayerID, ev.BuffID, ev.Remaining, ev.Duration, ev.MarkTargetID))
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "hunter_mark", dirX, dirY, formatTargetID(markTarget)))
			case "shield_bash":
				dirX, dirY = cardinalDir(dirX, dirY)
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "shield_bash", dirX, dirY, ""))
			case "whirlwind":
				dirX, dirY = cardinalDir(dirX, dirY)
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "whirlwind", dirX, dirY, ""))
			case "warrior_dash":
				if d.StartX != nil && d.StartY != nil {
					c.hub.world.AdoptDashStart(c.characterID, *d.StartX, *d.StartY, dashStartMaxDrift)
				}
				c.hub.world.DashPlayer(c.characterID, dirX, dirY, game.AbilityHitRange("warrior_dash"))
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "warrior_dash", dirX, dirY, ""))
			default:
				continue
			}

		case "chat_message":
			if !c.spawned {
				continue
			}
			var d ChatMessageSendData
			if json.Unmarshal(env.Data, &d) != nil {
				continue
			}
			text, ok := sanitizeChat(d.Text)
			if !ok {
				continue
			}
			c.hub.world.SetLastChat(c.characterID, text)
			c.hub.Broadcast(encode("chat_message", ChatMessageData{
				PlayerID: c.characterID,
				Text:     text,
			}))

		case "chat_typing":
			if !c.spawned {
				continue
			}
			var d ChatTypingSendData
			if json.Unmarshal(env.Data, &d) != nil {
				continue
			}
			c.hub.Broadcast(encode("chat_typing", ChatTypingData{
				PlayerID: c.characterID,
				Typing:   d.Typing,
			}))

		case "friend_add":
			if !c.spawned {
				continue
			}
			var d FriendAddSendData
			if json.Unmarshal(env.Data, &d) != nil || d.TargetCharacterID <= 0 {
				continue
			}
			c.handleFriendAdd(database, d.TargetCharacterID)

		case "friend_respond":
			if !c.spawned {
				continue
			}
			var d FriendRespondSendData
			if json.Unmarshal(env.Data, &d) != nil || d.FromAccountID <= 0 {
				continue
			}
			c.handleFriendRespond(database, d.FromAccountID, d.Accept)

		case "friend_remove":
			if !c.spawned {
				continue
			}
			var d FriendRemoveSendData
			if json.Unmarshal(env.Data, &d) != nil || d.FriendAccountID <= 0 {
				continue
			}
			c.handleFriendRemove(database, d.FriendAccountID)

		case "pm_send":
			if !c.spawned {
				continue
			}
			var d PmSendData
			if json.Unmarshal(env.Data, &d) != nil || d.TargetCharacterID <= 0 {
				continue
			}
			c.handlePmSend(database, d.TargetCharacterID, d.Text)

		case "ability_hit":
			if !c.spawned {
				continue
			}
			var d AbilityHitSendData
			if json.Unmarshal(env.Data, &d) != nil || d.TargetID <= 0 || d.Ability == "" {
				continue
			}
			if d.TargetID == c.characterID {
				continue
			}
			damage := game.DamageForAbility(d.Ability)
			if damage <= 0 {
				continue
			}
			if d.Ability == "slash" {
				damage += c.hub.world.SwordStrikeBonus(c.characterID)
			}
			if _, _, ok := c.hub.world.Position(d.TargetID); !ok {
				continue
			}
			if !c.hub.world.ValidateAbilityHit(c.characterID, d.TargetID, d.Ability) {
				continue
			}
			if !c.hub.world.PvPAllowedBetween(c.characterID, d.TargetID) {
				continue
			}
			damage = int(float64(damage) * c.hub.world.DamageDealtMultiplier(c.characterID))
			damage = int(float64(damage) * c.hub.world.DamageTakenMultiplier(d.TargetID))
			if damage <= 0 {
				continue
			}
			hp, hpMax, justDied, ok := c.hub.world.ApplyDamage(d.TargetID, damage)
			if !ok {
				continue
			}
			c.hub.Broadcast(encode("player_hit", PlayerHitData{
				AttackerID: c.characterID,
				TargetID:   d.TargetID,
				Damage:     damage,
				Ability:    d.Ability,
				Hp:         hp,
				HpMax:      hpMax,
			}))
			if justDied {
				_ = database.AddPvPKill(context.Background(), c.characterID)
				c.hub.HandlePlayerDeath(database, d.TargetID, c.characterID)
			}
			c.grantCombatSkillXP(c.characterID, d.TargetID, d.Ability, damage)

		case "ability_hit_npc":
			if !c.spawned {
				continue
			}
			var d AbilityHitNpcSendData
			if json.Unmarshal(env.Data, &d) != nil || d.TargetNpcID >= 0 || d.Ability == "" {
				continue
			}
			damage := game.DamageForAbility(d.Ability)
			if damage <= 0 {
				continue
			}
			if d.Ability == "slash" {
				damage += c.hub.world.SwordStrikeBonus(c.characterID)
			}
			if _, _, ok := c.hub.world.NpcPosition(d.TargetNpcID); !ok {
				continue
			}
			if !c.hub.world.ValidateNpcHit(c.characterID, d.TargetNpcID, d.Ability) {
				continue
			}
			damage = int(float64(damage) * c.hub.world.DamageDealtMultiplier(c.characterID))
			if damage <= 0 {
				continue
			}
			hit, ok := c.hub.world.ApplyDamageToNpc(d.TargetNpcID, damage)
			if !ok {
				continue
			}
			c.hub.Broadcast(BuildNpcHit(c.characterID, d.TargetNpcID, damage, d.Ability, hit.HP, hit.HPMax))
			c.hub.ProcessBossEvents(c.hub.world.DrainPendingBossEvents())
			c.grantPvEXP(database, d.Ability, damage, hit)

		case "ability_use":
			if !c.spawned {
				continue
			}
			var d AbilityUseSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Ability == "" {
				continue
			}
			if d.Ability == "bandage" {
				if !c.hub.world.StartBandageHoT(c.characterID) {
					continue
				}
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "use_bandage", 0, 0, ""))
				continue
			}
			switch d.Ability {
			case game.BuffBattleShout, game.BuffIronSkin:
				ev, ok := c.hub.world.ApplyPlayerBuff(c.characterID, d.Ability, 0)
				if !ok {
					continue
				}
				c.hub.Broadcast(BuildPlayerBuff(ev.PlayerID, ev.BuffID, ev.Remaining, ev.Duration, ev.MarkTargetID))
				action := "battle_shout"
				if d.Ability == game.BuffIronSkin {
					action = "iron_skin"
				}
				c.hub.Broadcast(BuildPlayerAction(c.characterID, action, 0, 0, ""))
				continue
			}
			amount := game.HealForAbility(d.Ability)
			if amount <= 0 {
				continue
			}
			hp, hpMax, ok := c.hub.world.ApplyHeal(c.characterID, amount)
			if !ok {
				continue
			}
			c.hub.Broadcast(encode("player_heal", PlayerHealData{
				PlayerID: c.characterID,
				Amount:   amount,
				Ability:  d.Ability,
				Hp:       hp,
				HpMax:    hpMax,
			}))
			if d.Ability == "second_wind" {
				c.hub.Broadcast(BuildPlayerAction(c.characterID, "second_wind", 0, 0, ""))
			}

		case "build_house":
			if !c.spawned {
				continue
			}
			var d BuildHouseSendData
			_ = json.Unmarshal(env.Data, &d)
			playerX, playerY, ok := c.hub.world.Position(c.characterID)
			if !ok {
				continue
			}
			px, py := playerX, playerY
			if d.X != nil {
				px = *d.X
			}
			if d.Y != nil {
				py = *d.Y
			}
			if game.TooFarToPlace(playerX, playerY, px, py) {
				c.safeSend(encode("error", MessageData{Message: "Move closer to place the house."}))
				continue
			}
			name, _ := c.hub.world.PlayerName(c.characterID)
			ctx := context.Background()
			if existing, err := database.GetHouseByAccount(ctx, c.accountID); err == nil {
				if existing.CharacterID == c.characterID {
					c.safeSend(encode("error", MessageData{Message: "You already have a house."}))
					continue
				}
				c.safeSend(encode("error", MessageData{Message: "Your account already has a homestead — reclaim the key from your corpse or the ground."}))
				continue
			}
			if _, msg, ok := c.hub.world.BuildHouse(c.characterID, name, px, py); !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			house, err := database.CreateHouse(context.Background(), c.characterID, name, px, py)
			if err != nil {
				if errors.Is(err, db.ErrHouseExists) {
					c.safeSend(encode("error", MessageData{Message: "You already have a house."}))
				} else {
					c.safeSend(encode("error", MessageData{Message: "Could not build house."}))
				}
				continue
			}
			state := c.hub.world.RegisterHouse(house)
			inv, err := database.GrantHouseKey(context.Background(), c.characterID, house.ID)
			if err != nil {
				c.safeSend(encode("error", MessageData{Message: "Could not grant homestead key."}))
				continue
			}
			gameInv := game.InventoryFromDB(inv)
			gameInv = game.AppendItems(gameInv, game.FarmStarterKit())
			_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(gameInv))
			c.hub.world.SetPlayerInventory(c.characterID, gameInv)
			c.safeSend(BuildInventory(gameInv))
			c.hub.PersistDirtyFurniture()
			c.hub.Broadcast(BuildHouseBuilt(state))

		case "farm_action":
			if !c.spawned {
				continue
			}
			var d FarmActionSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Action == "" {
				continue
			}
			result, msg, ok := c.hub.world.ApplyFarmAction(c.characterID, d.Action, d.TileX, d.TileY, d.ItemID, d.Slot, d.AnimalID)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			if result.Inventory != nil {
				_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(result.Inventory))
				c.safeSend(BuildInventory(result.Inventory))
			}
			c.hub.PersistDirtyFarms()
			c.hub.Broadcast(BuildHouseUpdated(result.House))
			if result.PlayerAction != "" {
				c.hub.Broadcast(BuildPlayerAction(c.characterID, result.PlayerAction, result.DirX, result.DirY, ""))
			}
			if result.GrantedXP > 0 {
				c.sendSkillXpGain(c.characterID, result.Skill, result.GrantedXP, game.SkillGrantResult{
					SkillID: result.Skill, Xp: result.Xp, Level: result.Level, LeveledUp: result.LeveledUp,
				})
			}

		case "fish_action":
			if !c.spawned {
				continue
			}
			var d FishActionSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Action == "" {
				continue
			}
			result, msg, ok := c.hub.world.ApplyFishAction(c.characterID, d.Action, d.TileX, d.TileY)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				if result.PlayerAction != "" {
					c.hub.Broadcast(BuildPlayerAction(c.characterID, result.PlayerAction, result.DirX, result.DirY, ""))
				}
				continue
			}
			if result.Inventory != nil {
				_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(result.Inventory))
				c.safeSend(BuildInventory(result.Inventory))
			}
			if result.ItemID != "" {
				c.safeSend(encode("fish_result", FishResultData{
					ItemID: result.ItemID, Name: result.ItemName, WeightKg: result.WeightKg, BaitUsed: result.BaitUsed,
				}))
			}
			if result.PlayerAction != "" {
				c.hub.Broadcast(BuildPlayerAction(c.characterID, result.PlayerAction, result.DirX, result.DirY, ""))
			}
			if result.GrantedXP > 0 {
				c.sendSkillXpGain(c.characterID, result.Skill, result.GrantedXP, game.SkillGrantResult{
					SkillID: result.Skill, Xp: result.Xp, Level: result.Level, LeveledUp: result.LeveledUp,
				})
			}

		case "smith_action":
			if !c.spawned {
				continue
			}
			var d SmithActionSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Station == "" || d.ItemID == "" {
				continue
			}
			result, msg, ok := c.hub.world.ApplySmithAction(c.characterID, d.Station, d.ItemID, d.Slot)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(result.Inventory))
			c.safeSend(BuildInventory(result.Inventory))
			c.safeSend(encode("smith_result", SmithResultData{
				Station: d.Station, ItemID: result.ResultID, Name: result.ResultName, Used: result.Used,
			}))
			c.hub.Broadcast(BuildPlayerAction(c.characterID, result.PlayerAction, result.DirX, result.DirY, ""))
			c.sendSkillXpGain(c.characterID, result.Skill, result.GrantedXP, game.SkillGrantResult{
				SkillID: result.Skill, Xp: result.Xp, Level: result.Level, LeveledUp: result.LeveledUp,
			})

		case "cook_action":
			if !c.spawned {
				continue
			}
			var d CookActionSendData
			if json.Unmarshal(env.Data, &d) != nil || d.ItemID == "" {
				continue
			}
			result, msg, ok := c.hub.world.ApplyCookAction(c.characterID, d.ItemID, d.Slot)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			if result.Inventory != nil {
				_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(result.Inventory))
				c.safeSend(BuildInventory(result.Inventory))
			}
			c.safeSend(encode("cook_result", CookResultData{
				ItemID: result.ResultID, Name: result.ResultName,
			}))
			if result.PlayerAction != "" {
				c.hub.Broadcast(BuildPlayerAction(c.characterID, result.PlayerAction, 0, 0, ""))
			}
			if result.GrantedXP > 0 {
				c.sendSkillXpGain(c.characterID, result.Skill, result.GrantedXP, game.SkillGrantResult{
					SkillID: result.Skill, Xp: result.Xp, Level: result.Level, LeveledUp: result.LeveledUp,
				})
			}

		case "destroy_house":
			if !c.spawned {
				continue
			}
			state, inv, ok := c.hub.world.DestroyPlayerHouse(c.characterID)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: "You do not have a homestead to destroy."}))
				continue
			}
			ctx := context.Background()
			_ = database.DeleteHouse(ctx, state.ID)
			if saved, err := database.RevokeHouseKey(ctx, c.characterID, state.ID); err == nil {
				inv = game.InventoryFromDB(saved)
				c.hub.world.SetPlayerInventory(c.characterID, inv)
			} else if inv != nil {
				_ = database.SaveCharacterInventory(ctx, c.characterID, game.InventoryToDB(inv))
			}
			c.safeSend(BuildInventory(inv))
			c.hub.Broadcast(BuildHouseRemoved(state.ID, state.OwnerID))

		case "inventory_move":
			if !c.spawned {
				continue
			}
			var d InventoryMoveSendData
			if json.Unmarshal(env.Data, &d) != nil {
				continue
			}
			newInv, msg, ok := c.hub.world.MoveInventorySlot(c.characterID, d.FromSlot, d.ToSlot)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(newInv))
			c.safeSend(BuildInventory(newInv))

		case "drop_item":
			if !c.spawned {
				continue
			}
			var d DropItemSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Slot < 0 {
				continue
			}
			newInv, dropState, msg, ok := c.hub.world.DropInventorySlot(c.characterID, d.Slot, d.X, d.Y)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			row, err := database.CreateWorldItemDrop(context.Background(), db.WorldItemDrop{
				ItemID: dropState.ItemID, HouseID: dropState.HouseID, Count: dropState.Count,
				X: dropState.X, Y: dropState.Y, SourceCharacterID: c.characterID,
			})
			if err != nil {
				c.safeSend(encode("error", MessageData{Message: "Could not drop item."}))
				continue
			}
			dropState = c.hub.world.RegisterDrop(row)
			_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(newInv))
			c.safeSend(BuildInventory(newInv))
			c.hub.Broadcast(BuildWorldItemAdded(dropState))

		case "equip_cosmetic":
			if !c.spawned {
				continue
			}
			var d EquipCosmeticSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Slot < 0 {
				continue
			}
			head, msg, ok := c.hub.world.EquipCosmeticFromSlot(c.characterID, d.Slot)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			cosmetics := db.EquippedCosmetics{}
			if head != "" {
				cosmetics[game.CosmeticSlotHead] = head
			}
			_ = database.SaveCharacterCosmetics(context.Background(), c.characterID, cosmetics)

		case "pickup_item":
			if !c.spawned {
				continue
			}
			var d PickupItemSendData
			if json.Unmarshal(env.Data, &d) != nil || d.DropID <= 0 {
				continue
			}
			dropState, msg, ok := c.hub.world.CanPickupDrop(c.characterID, d.DropID)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			if _, ok := c.hub.world.RemoveDrop(d.DropID); !ok {
				c.safeSend(encode("error", MessageData{Message: "That item is gone."}))
				continue
			}
			_ = database.DeleteWorldItemDrop(context.Background(), d.DropID)
			item := game.InventoryItem{ItemID: dropState.ItemID, Count: dropState.Count, HouseID: dropState.HouseID}
			newInv := c.hub.world.AddInventoryItem(c.characterID, item)
			_ = database.SaveCharacterInventory(context.Background(), c.characterID, game.InventoryToDB(newInv))
			if dropState.ItemID == db.ItemHouseKey && dropState.HouseID > 0 {
				ownerName, _ := c.hub.world.PlayerName(c.characterID)
				if row, err := database.TransferHouse(context.Background(), dropState.HouseID, c.characterID, ownerName); err == nil {
					if state, ok := c.hub.world.TransferHouse(row.ID, c.characterID, ownerName); ok {
						c.hub.Broadcast(BuildHouseUpdated(state))
					}
				}
			}
			c.safeSend(BuildInventory(newInv))
			c.hub.Broadcast(BuildWorldItemRemoved(d.DropID))

		case "place_furniture":
			if !c.spawned {
				continue
			}
			var d PlaceFurnitureSendData
			if json.Unmarshal(env.Data, &d) != nil || d.Type == "" {
				continue
			}
			item := game.FurnitureItem{Type: d.Type, X: d.X, Y: d.Y}
			state, msg, ok := c.hub.world.PlaceFurniture(c.characterID, item)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			if items, ok := c.hub.world.FurnitureForSave(c.characterID); ok {
				_ = database.SaveHouseFurniture(context.Background(), c.characterID, dbFurnitureToDB(items))
			}
			c.hub.Broadcast(BuildHouseUpdated(state))

		case "remove_furniture":
			if !c.spawned {
				continue
			}
			var d RemoveFurnitureSendData
			if json.Unmarshal(env.Data, &d) != nil {
				continue
			}
			state, msg, ok := c.hub.world.RemoveFurniture(c.characterID, d.X, d.Y)
			if !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
				continue
			}
			if items, ok := c.hub.world.FurnitureForSave(c.characterID); ok {
				_ = database.SaveHouseFurniture(context.Background(), c.characterID, dbFurnitureToDB(items))
			}
			c.hub.Broadcast(BuildHouseUpdated(state))

		case "house_enter":
			if !c.spawned {
				continue
			}
			var d HouseEnterSendData
			if json.Unmarshal(env.Data, &d) != nil || d.HouseID <= 0 {
				continue
			}
			if msg, ok := c.hub.world.EnterHouse(c.characterID, d.HouseID); !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
			}

		case "house_exit":
			if !c.spawned {
				continue
			}
			if msg, ok := c.hub.world.ExitHouse(c.characterID); !ok {
				c.safeSend(encode("error", MessageData{Message: msg}))
			}

		case "logout":
			if !c.spawned {
				continue
			}
			var d LogoutData
			_ = json.Unmarshal(env.Data, &d)
			if d.Stamina != nil || d.Mana != nil {
				stamina, mana := 100.0, 100.0
				if _, s, m, ok := c.hub.world.VitalsForSave(c.characterID); ok {
					stamina, mana = s, m
				}
				if d.Stamina != nil {
					stamina = *d.Stamina
				}
				if d.Mana != nil {
					mana = *d.Mana
				}
				c.hub.world.SetClientVitals(c.characterID, stamina, mana)
			}
			if x, y, ok := c.hub.world.Position(c.characterID); ok {
				_ = database.SaveCharacterPosition(context.Background(), c.characterID, x, y)
				log.Printf("logout save account_id=%d character_id=%d pos=(%.0f,%.0f)",
					c.accountID, c.characterID, x, y)
			}
			return
		}
	}
}

func cardinalDir(dirX, dirY float64) (float64, float64) {
	if math.Abs(dirX) > math.Abs(dirY) {
		if dirX >= 0 {
			return 1, 0
		}
		return -1, 0
	}
	if dirY >= 0 {
		return 0, 1
	}
	return 0, -1
}

func projectileSpawnPoint(x, y, dirX, dirY float64) (float64, float64) {
	const playerRadius = 6.0
	const torsoYOffset = -5.5
	const spawnOffset = 4.0
	ox := x + dirX*(playerRadius+spawnOffset)
	oy := y + torsoYOffset + dirY*(playerRadius+spawnOffset)
	return ox, oy
}

func normalizeDir(dirX, dirY float64) (float64, float64) {
	if l := math.Hypot(dirX, dirY); l > 0.01 {
		return dirX / l, dirY / l
	}
	return 0, 1
}

func nameWithSuffix(base string, number int) string {
	suffix := fmt.Sprintf("_%d", number)
	for len(base)+len(suffix) > 24 && len(base) > 0 {
		_, size := utf8.DecodeLastRuneInString(base)
		base = base[:len(base)-size]
	}
	return base + suffix
}

func defaultPlayerAppearance() game.PlayerAppearance {
	return game.PlayerAppearance{
		Gender: "male", SkinTone: "fair", EyeColor: "brown", HairStyleID: "farm-hair-josh-brown",
		SkinBrightness: 100, EyeBrightness: 100, HairBrightness: 100,
	}
}

func validateCharacterAppearance(race string, appearance game.PlayerAppearance) (string, game.PlayerAppearance, bool) {
	race = strings.ToLower(strings.TrimSpace(race))
	if race == "" {
		race = "human"
	}
	switch race {
	case "human", "elf", "dwarf", "orc", "halfling", "undead":
	default:
		return "", game.PlayerAppearance{}, false
	}

	if appearance.SkinTone == "" && appearance.EyeColor == "" && appearance.HairStyleID == "" {
		appearance = defaultPlayerAppearance()
	}
	appearance.Gender = strings.ToLower(appearance.Gender)
	if appearance.Gender == "" {
		appearance.Gender = "male"
	}
	if appearance.Gender != "male" && appearance.Gender != "female" {
		return "", game.PlayerAppearance{}, false
	}
	appearance.SkinTone = strings.ToLower(appearance.SkinTone)
	appearance.EyeColor = strings.ToLower(appearance.EyeColor)
	switch appearance.SkinTone {
	case "fair", "tan", "olive", "dark":
	default:
		return "", game.PlayerAppearance{}, false
	}
	switch appearance.EyeColor {
	case "brown", "blue", "green", "gray":
	default:
		return "", game.PlayerAppearance{}, false
	}
	switch appearance.HairStyleID {
	case "farm-hair-josh-brown", "farm-hair-josh-black", "farm-hair-josh-blonde", "farm-hair-josh-ginger",
		"farm-hair-lyria-brown", "farm-hair-lyria-black", "farm-hair-lyria-blonde", "farm-hair-lyria-ginger":
	default:
		return "", game.PlayerAppearance{}, false
	}
	if appearance.SkinHue < 0 || appearance.SkinHue > 360 ||
		appearance.EyeHue < 0 || appearance.EyeHue > 360 ||
		appearance.HairHue < 0 || appearance.HairHue > 360 ||
		appearance.SkinSaturation < 0 || appearance.SkinSaturation > 100 ||
		appearance.EyeSaturation < 0 || appearance.EyeSaturation > 100 ||
		appearance.HairSaturation < 0 || appearance.HairSaturation > 100 ||
		appearance.SkinBrightness < 0 || appearance.SkinBrightness > 100 ||
		appearance.EyeBrightness < 0 || appearance.EyeBrightness > 100 ||
		appearance.HairBrightness < 0 || appearance.HairBrightness > 100 {
		return "", game.PlayerAppearance{}, false
	}
	return race, appearance, true
}

func formatTargetID(id int64) string {
	return strconv.FormatInt(id, 10)
}

func (c *Client) broadcastProjectileCast(playerID int64, spellID string, dirX, dirY float64) {
	x, y, ok := c.hub.world.Position(playerID)
	if !ok {
		return
	}
	dirX, dirY = normalizeDir(dirX, dirY)
	dirX, dirY = cardinalDir(dirX, dirY)
	ox, oy := projectileSpawnPoint(x, y, dirX, dirY)
	c.hub.Broadcast(encode("projectile_spawn", ProjectileSpawnData{
		OwnerID: playerID,
		SpellID: spellID,
		X:       ox,
		Y:       oy,
		DirX:    dirX,
		DirY:    dirY,
	}))
	action := "cast_fireball"
	if spellID == "ice_shard" {
		action = "cast_ice_shard"
	} else if spellID == "poison_bolt" {
		action = "cast_poison_bolt"
	}
	c.hub.Broadcast(BuildPlayerAction(playerID, action, dirX, dirY, ""))
}

func (c *Client) sendSkillXpGain(playerID int64, skill string, amount int64, r game.SkillGrantResult) {
	_, total, _ := c.hub.world.PlayerSkillsSnapshot(playerID)
	msg := SkillXpGainData{
		PlayerID:  playerID,
		SkillID:   skill,
		Amount:    amount,
		Xp:        r.Xp,
		Level:     r.Level,
		LeveledUp: r.LeveledUp,
		TotalXp:   total,
	}
	if skill == skills.Hitpoints {
		if hp, hpMax, ok := c.hub.world.PlayerHP(playerID); ok {
			msg.Hp = hp
			msg.HpMax = hpMax
		}
	}
	payload := BuildSkillXpGain(msg)
	if playerID == c.characterID {
		c.safeSend(payload)
	} else {
		c.hub.SendToCharacter(playerID, payload, false)
	}
}

func (c *Client) grantCombatSkillXP(attackerID, defenderID int64, ability string, damage int) {
	att, def := skills.CombatXP(ability, damage)
	for skill, amt := range att {
		if r, ok := c.hub.world.GrantSkillXP(attackerID, skill, amt); ok {
			c.sendSkillXpGain(attackerID, skill, amt, r)
		}
	}
	for skill, amt := range def {
		if r, ok := c.hub.world.GrantSkillXP(defenderID, skill, amt); ok {
			c.sendSkillXpGain(defenderID, skill, amt, r)
		}
	}
}

// grantPvEXP rewards the attacker for hitting a mob or boss: per-hit combat XP,
// plus a kill bonus and loot when the hit was the killing blow.
func (c *Client) grantPvEXP(database *db.DB, ability string, damage int, hit game.NpcHit) {
	att, _ := skills.CombatXP(ability, damage)
	for skill, amt := range att {
		if r, ok := c.hub.world.GrantSkillXP(c.characterID, skill, amt); ok {
			c.sendSkillXpGain(c.characterID, skill, amt, r)
		}
	}
	if !hit.Died {
		return
	}
	if bonus := game.NpcKillXP(hit.DefID); bonus > 0 {
		if r, ok := c.hub.world.GrantSkillXP(c.characterID, skills.Strength, bonus); ok {
			c.sendSkillXpGain(c.characterID, skills.Strength, bonus, r)
		}
	}
	c.hub.dropNpcLoot(context.Background(), database, hit.DefID, hit.X, hit.Y)
}

func (c *Client) writePump() {
	for {
		select {
		case msg := <-c.send:
			_ = c.conn.SetWriteDeadline(time.Now().Add(writeTimeout))
			if err := c.conn.WriteMessage(websocket.TextMessage, msg); err != nil {
				c.close()
				return
			}
		case <-c.closed:
			return
		}
	}
}

// dashStartMaxDrift is how far the client's dash start may sit from the server
// position and still be accepted (covers a round trip of walking).
const dashStartMaxDrift = 48.0
