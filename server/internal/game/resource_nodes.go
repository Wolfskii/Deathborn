package game

import (
	"fmt"
	"math"
	"sort"

	"github.com/deathborn/server/internal/skills"
	"github.com/deathborn/server/internal/worldmap"
)

// resourceDef says what a gatherable node yields and what a player needs.
type resourceDef struct {
	action     string // player_action other clients play: "chop" or "mine"
	skill      string
	minLevel   int
	xp         int64
	itemID     string
	depleteSec float64 // time before the node can be gathered again
}

// resourceDefs is keyed by node kind. Rock kinds are "rock_" plus the ore
// name the map places (worldmap.OreCopper, worldmap.OreIron).
var resourceDefs = map[string]resourceDef{
	"tree":        {action: "chop", skill: skills.Woodcutting, minLevel: 1, xp: 38, itemID: "logs", depleteSec: 45},
	"rock_copper": {action: "mine", skill: skills.Mining, minLevel: 1, xp: 35, itemID: "copper_ore", depleteSec: 60},
	"rock_iron":   {action: "mine", skill: skills.Mining, minLevel: 15, xp: 60, itemID: "iron_ore", depleteSec: 60},
}

// gatherReachPx is how far a player can stand from a node's anchor and still gather.
const gatherReachPx = PickupRange + 16

// resourceNode is one gatherable tree or rock.
type resourceNode struct {
	id            int64
	kind          string
	x, y          float64
	large         bool // ore rocks: a double boulder
	depleted      bool
	depletedUntil float64 // resource clock time when the node becomes available again
}

// NodeInfo is a resource node as sent to clients.
type NodeInfo struct {
	ID       int64   `json:"id"`
	Kind     string  `json:"kind"`
	X        float64 `json:"x"`
	Y        float64 `json:"y"`
	Depleted bool    `json:"depleted"`
	Large    bool    `json:"large,omitempty"`
}

// GatherResult describes a successful gather, for the gatherer's client.
type GatherResult struct {
	NodeID    int64
	Item      InventoryItem
	Grant     SkillGrantResult
	Inventory []InventoryItem
	// PlayerAction is the swing to show other players, facing DirX/DirY (cardinal).
	PlayerAction string
	DirX, DirY   float64
}

// buildResourceNodes creates one node per tree, then one per ore rock, in the
// map's stable order. Ids start at 1, so tree ids do not move when rocks are
// added after them.
func buildResourceNodes(terrain *worldmap.Map) map[int64]*resourceNode {
	nodes := make(map[int64]*resourceNode)
	var id int64
	for _, tp := range terrain.TreePositions() {
		id++
		nodes[id] = &resourceNode{id: id, kind: "tree", x: tp.X, y: tp.Y}
	}
	for _, op := range terrain.OrePositions() {
		kind := "rock_" + op.Ore
		if _, ok := resourceDefs[kind]; !ok {
			continue
		}
		id++
		nodes[id] = &resourceNode{id: id, kind: kind, x: op.X, y: op.Y, large: op.Large}
	}
	return nodes
}

// NodeList returns every resource node in id order.
func (w *World) NodeList() []NodeInfo {
	w.mu.RLock()
	defer w.mu.RUnlock()
	out := make([]NodeInfo, 0, len(w.nodes))
	for _, n := range w.nodes {
		out = append(out, NodeInfo{ID: n.id, Kind: n.kind, X: n.x, Y: n.y, Depleted: n.depleted, Large: n.large})
	}
	sort.Slice(out, func(i, j int) bool { return out[i].ID < out[j].ID })
	return out
}

// ApplyGather checks range, level, depletion and bag space, then grants the
// skill XP and the item and depletes the node. On failure it returns a
// message the player can read.
func (w *World) ApplyGather(playerID, nodeID int64) (GatherResult, string, bool) {
	w.mu.Lock()
	p, ok := w.players[playerID]
	if !ok || p.dead {
		w.mu.Unlock()
		return GatherResult{}, "Cannot gather right now.", false
	}
	if p.insideHouseID != 0 {
		w.mu.Unlock()
		return GatherResult{}, "Leave the house first.", false
	}
	n, ok := w.nodes[nodeID]
	if !ok {
		w.mu.Unlock()
		return GatherResult{}, "Nothing to gather there.", false
	}
	def, ok := resourceDefs[n.kind]
	if !ok {
		w.mu.Unlock()
		return GatherResult{}, "Nothing to gather there.", false
	}
	if n.depleted {
		w.mu.Unlock()
		return GatherResult{}, "Already harvested.", false
	}
	if math.Hypot(p.x-n.x, p.y-n.y) > gatherReachPx {
		w.mu.Unlock()
		return GatherResult{}, "Too far away.", false
	}
	if level := p.skills.Level(def.skill); level < def.minLevel {
		w.mu.Unlock()
		return GatherResult{}, fmt.Sprintf("Your %s level is too low (need %d).", def.skill, def.minLevel), false
	}
	item := InventoryItem{ItemID: def.itemID, Count: 1}
	if !inventoryHasRoom(itemsToSlots(p.inventory), item) {
		w.mu.Unlock()
		return GatherResult{}, "Your bag is full.", false
	}
	n.depleted = true
	n.depletedUntil = w.nodeClock + def.depleteSec
	dirX, dirY := cardinalToward(n.x-p.x, n.y-p.y)
	w.mu.Unlock()

	// These take the lock themselves, so they run after it is released.
	grant, granted := w.GrantSkillXP(playerID, def.skill, def.xp)
	if !granted {
		return GatherResult{}, "Cannot gather right now.", false
	}
	inv := w.AddInventoryItem(playerID, item)
	return GatherResult{
		NodeID: nodeID, Item: item, Grant: grant, Inventory: inv,
		PlayerAction: def.action, DirX: dirX, DirY: dirY,
	}, "", true
}

// cardinalToward snaps a direction to the nearest of the four facings the
// character sprites have. A zero vector faces down.
func cardinalToward(dx, dy float64) (float64, float64) {
	if math.Abs(dx) > math.Abs(dy) {
		if dx < 0 {
			return -1, 0
		}
		return 1, 0
	}
	if dy < 0 {
		return 0, -1
	}
	return 0, 1
}

// TickNodes advances the resource clock and returns the ids of nodes that
// became available this tick, so clients can be told.
func (w *World) TickNodes(dt float64) []int64 {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.nodeClock += dt
	var back []int64
	for id, n := range w.nodes {
		if n.depleted && n.depletedUntil <= w.nodeClock {
			n.depleted = false
			back = append(back, id)
		}
	}
	sort.Slice(back, func(i, j int) bool { return back[i] < back[j] })
	return back
}
