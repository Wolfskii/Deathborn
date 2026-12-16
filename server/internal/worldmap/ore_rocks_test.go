package worldmap

import (
	"math"
	"testing"
)

func TestOrePositionsOnEmbeddedMap(t *testing.T) {
	m, err := LoadEmbedded()
	if err != nil {
		t.Fatalf("load embedded map: %v", err)
	}
	rocks := m.OrePositions()
	counts := map[string]int{}
	for _, r := range rocks {
		counts[r.Ore]++
	}
	t.Logf("ore rocks: %d copper, %d iron", counts[OreCopper], counts[OreIron])
	if counts[OreCopper] < 200 || counts[OreIron] < 100 {
		t.Fatalf("too few ore rocks: %v", counts)
	}

	minIronTiles := math.Inf(1)
	for _, r := range rocks {
		if !m.walkTile(r.X, r.Y) {
			t.Fatalf("%s rock at (%v,%v) is not on land", r.Ore, r.X, r.Y)
		}
		if r.Ore == OreIron {
			d := math.Hypot(r.X-m.DefaultSpawnX, r.Y-m.DefaultSpawnY) / m.TileSize
			minIronTiles = math.Min(minIronTiles, d)
		}
	}
	// Veins are judged by their region centre, so a rock can sit up to half a
	// region's diagonal closer than the limit.
	if limit := float64(oreIronMinTiles) - oreVeinRegionTiles; minIronTiles < limit {
		t.Fatalf("iron rock %.0f tiles from spawn, want at least %.0f", minIronTiles, limit)
	}

	for i, a := range rocks {
		for _, b := range rocks[i+1:] {
			if math.Hypot(a.X-b.X, a.Y-b.Y) < oreClearancePx-1 {
				t.Fatalf("rocks at (%v,%v) and (%v,%v) are closer than %v px", a.X, a.Y, b.X, b.Y, oreClearancePx)
			}
		}
	}

	again := m.OrePositions()
	if len(again) != len(rocks) || again[0] != rocks[0] || again[len(again)-1] != rocks[len(rocks)-1] {
		t.Fatal("ore order must be stable so node ids do not change between starts")
	}
}

func TestOreRocksBlockMovement(t *testing.T) {
	m, err := LoadEmbedded()
	if err != nil {
		t.Fatalf("load embedded map: %v", err)
	}
	r := m.OrePositions()[0]
	// Walk north into the rock from below: the player must stop short of it.
	startY := r.Y + 30
	x, y := m.ResolveMove(r.X, startY, 0, -60)
	if y < r.Y-oreColliderBottomInset {
		t.Fatalf("player walked through the rock: stopped at (%v,%v), rock base at y=%v", x, y, r.Y)
	}
}

func TestOreRocksKeepClearOfTrees(t *testing.T) {
	m, err := LoadEmbedded()
	if err != nil {
		t.Fatalf("load embedded map: %v", err)
	}
	trees := m.TreePositions()
	for _, r := range m.OrePositions() {
		for _, tp := range trees {
			if math.Abs(tp.X-r.X) > oreClearancePx || math.Abs(tp.Y-r.Y) > oreClearancePx {
				continue
			}
			if math.Hypot(tp.X-r.X, tp.Y-r.Y) < oreClearancePx-1 {
				t.Fatalf("rock at (%v,%v) crowds the tree at (%v,%v)", r.X, r.Y, tp.X, tp.Y)
			}
		}
	}
}
