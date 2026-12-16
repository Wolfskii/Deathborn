package game

import (
	"strings"
	"testing"

	"github.com/deathborn/server/internal/skills"
	"github.com/deathborn/server/internal/worldmap"
)

// newForgeWorld has a furnace at (0,0) and an anvil at (40,0), and one player
// standing between them holding the given items.
func newForgeWorld(t *testing.T, items ...InventoryItem) *World {
	t.Helper()
	w := &World{
		players: make(map[int64]*player),
		stations: []worldmap.StationPoint{
			{Kind: worldmap.StationFurnace, X: 0, Y: 0},
			{Kind: worldmap.StationAnvil, X: 40, Y: 0},
		},
	}
	w.AddPlayer(1, "Smith", "human", PlayerAppearance{}, 20, 10, nil, 0, items, "", PlayerVitals{})
	w.mu.Lock()
	w.players[1].skills = skills.NewSet()
	w.mu.Unlock()
	return w
}

func countItem(items []InventoryItem, id string) int {
	n := 0
	for _, it := range items {
		if it.ItemID == id {
			n += it.Count
		}
	}
	return n
}

func TestFurnaceSmeltsOreIntoBar(t *testing.T) {
	w := newForgeWorld(t, InventoryItem{Slot: 0, ItemID: "copper_ore", Count: 3})
	res, msg, ok := w.ApplySmithAction(1, worldmap.StationFurnace, "copper_ore", 0)
	if !ok {
		t.Fatalf("smelt failed: %s", msg)
	}
	if res.ResultID != "copper_bar" || res.Used != 1 || res.Skill != skills.Smithing || res.GrantedXP <= 0 {
		t.Fatalf("result = %+v", res)
	}
	if countItem(res.Inventory, "copper_ore") != 2 || countItem(res.Inventory, "copper_bar") != 1 {
		t.Fatalf("inventory = %+v, want 2 ore and 1 bar", res.Inventory)
	}
}

func TestFurnaceRefusesNonOre(t *testing.T) {
	w := newForgeWorld(t, InventoryItem{Slot: 0, ItemID: "potato", Count: 1})
	if _, msg, ok := w.ApplySmithAction(1, worldmap.StationFurnace, "potato", 0); ok || !strings.Contains(msg, "ore") {
		t.Fatalf("smelting a potato: ok=%v msg=%q", ok, msg)
	}
}

func TestAnvilForgesSwordFromBars(t *testing.T) {
	w := newForgeWorld(t, InventoryItem{Slot: 0, ItemID: "copper_bar", Count: 3})
	res, msg, ok := w.ApplySmithAction(1, worldmap.StationAnvil, "copper_bar", 0)
	if !ok {
		t.Fatalf("forge failed: %s", msg)
	}
	if res.ResultID != "copper_sword" || res.Used != 2 {
		t.Fatalf("result = %+v, want a copper sword from 2 bars", res)
	}
	if countItem(res.Inventory, "copper_bar") != 1 || countItem(res.Inventory, "copper_sword") != 1 {
		t.Fatalf("inventory = %+v", res.Inventory)
	}
}

func TestAnvilNeedsEnoughBars(t *testing.T) {
	w := newForgeWorld(t, InventoryItem{Slot: 0, ItemID: "copper_bar", Count: 1})
	_, msg, ok := w.ApplySmithAction(1, worldmap.StationAnvil, "copper_bar", 0)
	if ok || !strings.Contains(msg, "need 2 bars") {
		t.Fatalf("one bar: ok=%v msg=%q", ok, msg)
	}
	if n := countItem(w.players[1].inventory, "copper_bar"); n != 1 {
		t.Fatalf("a refused forge must keep the bar, have %d", n)
	}
}

func TestIronSwordNeedsSmithingLevel(t *testing.T) {
	w := newForgeWorld(t, InventoryItem{Slot: 0, ItemID: "iron_bar", Count: 3})
	if _, msg, ok := w.ApplySmithAction(1, worldmap.StationAnvil, "iron_bar", 0); ok || !strings.Contains(msg, "too low") {
		t.Fatalf("iron sword at level 1: ok=%v msg=%q", ok, msg)
	}
	w.players[1].skills[skills.Smithing] = skills.XpForLevel(20)
	if res, msg, ok := w.ApplySmithAction(1, worldmap.StationAnvil, "iron_bar", 0); !ok || res.ResultID != "iron_sword" {
		t.Fatalf("iron sword at level 20: ok=%v msg=%q", ok, msg)
	}
}

func TestSmithingNeedsToStandAtTheStation(t *testing.T) {
	w := newForgeWorld(t, InventoryItem{Slot: 0, ItemID: "copper_ore", Count: 1})
	w.players[1].x = 500
	if _, msg, ok := w.ApplySmithAction(1, worldmap.StationFurnace, "copper_ore", 0); ok || !strings.Contains(msg, "Stand next to the furnace") {
		t.Fatalf("far from furnace: ok=%v msg=%q", ok, msg)
	}
}

func TestSwordStrikeBonusUsesBestSwordCarried(t *testing.T) {
	w := newForgeWorld(t)
	if b := w.SwordStrikeBonus(1); b != 0 {
		t.Fatalf("no sword: bonus %d", b)
	}
	w.SetPlayerInventory(1, []InventoryItem{
		{Slot: 0, ItemID: "farm_sword", Count: 1},
		{Slot: 1, ItemID: "copper_sword", Count: 1},
		{Slot: 2, ItemID: "iron_sword", Count: 1},
	})
	if b := w.SwordStrikeBonus(1); b != swordStrikeBonus["iron_sword"] {
		t.Fatalf("bonus = %d, want the iron sword's %d", b, swordStrikeBonus["iron_sword"])
	}
}

func TestSwordsDoNotStack(t *testing.T) {
	for _, id := range []string{"farm_sword", "copper_sword", "iron_sword"} {
		if n := maxStack(id); n != 1 {
			t.Fatalf("%s stacks to %d, want 1", id, n)
		}
	}
}

func TestEmbeddedMapHasTownForge(t *testing.T) {
	terrain, err := worldmap.LoadEmbedded()
	if err != nil {
		t.Fatalf("load embedded map: %v", err)
	}
	w := NewWorld(terrain)
	kinds := map[string]bool{}
	for _, s := range w.StationList() {
		kinds[s.Kind] = true
		if z, ok := w.ZoneAt(s.X, s.Y); !ok || z.ID != "starter_town" {
			t.Fatalf("%s at (%v,%v) is not in Starter Town", s.Kind, s.X, s.Y)
		}
	}
	if !kinds[worldmap.StationFurnace] || !kinds[worldmap.StationAnvil] {
		t.Fatalf("stations = %v, want a furnace and an anvil", kinds)
	}
	// A player on the spawn point must be able to walk away freely.
	sx, sy := w.DefaultSpawn()
	for _, d := range [][2]float64{{0, 1}, {1, 0}, {-1, 0}} {
		x, y := terrain.ResolveMove(sx, sy, d[0]*20, d[1]*20)
		if x == sx && y == sy {
			t.Fatalf("player on spawn is stuck moving %v", d)
		}
	}
}
