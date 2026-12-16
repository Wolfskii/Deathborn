package worldmap

import "math"

// Ore rocks are mineable boulders placed in clusters ("veins"). They live in the
// foliage index so movement, house placement and the client's colliders treat
// them like any other solid prop. The client draws them from the node list the
// server sends, so only the collider numbers below are mirrored in
// client/Deathborn.Client/Rendering/WorldFoliage.cs (OreCollider*).

// Ore kinds.
const (
	OreCopper = "copper"
	OreIron   = "iron"
)

const (
	// The world is split into square regions; a few of them hold a vein.
	oreVeinRegionTiles = 24
	oreVeinChance      = 60 // per mille of regions
	// Inside a vein, the chance per foliage stride cell that a rock stands there.
	oreRockChance = 60 // per mille
	// Iron only appears this far from spawn, so the better ore costs a trip
	// through PvP land.
	oreIronMinTiles = 220
	oreIronChance   = 35 // percent of veins past oreIronMinTiles
	// Keep this much room between a rock and any tree or other rock.
	oreClearancePx = 30
)

// Collider in world px, measured from the rock's anchor (bottom centre of its
// 32x16 sprite cell, drawn at 1 world px per art px). Keep in sync with the
// client's OreCollider* constants.
const (
	oreColliderBottomInset = 2.0
	oreColliderHeight      = 8.0
	oreColliderHalfSingle  = 8.0
	oreColliderHalfDouble  = 11.0
)

// OrePoint is an ore rock's anchor (bottom centre of the sprite) in world px.
type OrePoint struct {
	X, Y  float64
	Ore   string
	Large bool // a double boulder rather than a single one
}

// placeOreVeins adds ore rocks to the index. It runs after trees are placed so
// rocks can keep clear of them.
func (m *Map) placeOreVeins(idx *foliageIndex, towns []townRect, townPad, spawnClear float64) {
	spawnTx := int(m.DefaultSpawnX / m.TileSize)
	spawnTy := int(m.DefaultSpawnY / m.TileSize)
	for ty := 0; ty < m.TileHeight; ty += foliageLandStride {
		for tx := 0; tx < m.TileWidth; tx += foliageLandStride {
			rx, ry := tx/oreVeinRegionTiles, ty/oreVeinRegionTiles
			if foliageHash(rx, ry, 40)%1000 >= oreVeinChance {
				continue
			}
			if foliageHash(tx, ty, 41)%1000 >= oreRockChance {
				continue
			}
			if !m.isLand(tx, ty) || !m.isInland(tx, ty) {
				continue
			}
			x, y := m.jitteredPosition(tx, ty)
			if m.inTown(towns, townPad, x, y) || m.nearSpawn(spawnClear, x, y) {
				continue
			}
			if idx.anyNear(x, y, oreClearancePx) {
				continue
			}
			ore := OreCopper
			regionCx := (rx*oreVeinRegionTiles + oreVeinRegionTiles/2) - spawnTx
			regionCy := (ry*oreVeinRegionTiles + oreVeinRegionTiles/2) - spawnTy
			far := math.Hypot(float64(regionCx), float64(regionCy)) >= oreIronMinTiles
			if far && foliageHash(rx, ry, 42)%100 < oreIronChance {
				ore = OreIron
			}
			large := foliageHash(tx, ty, 43)%3 == 0
			idx.addOre(x, y, ore, large)
		}
	}
}

func (idx *foliageIndex) addOre(x, y float64, ore string, large bool) {
	half := oreColliderHalfSingle
	if large {
		half = oreColliderHalfDouble
	}
	bottom := y - oreColliderBottomInset
	idx.circles = append(idx.circles, foliageCircle{
		kind:         foliageOre,
		x:            x,
		y:            y,
		ore:          ore,
		large:        large,
		squareHalf:   half,
		squareHeight: oreColliderHeight,
		squareBottom: bottom,
		spriteLeft:   x - 16,
		spriteTop:    y - 16,
		spriteRight:  x + 16,
		spriteBottom: y,
	})
	if half+4 > idx.queryPad {
		idx.queryPad = half + 4
	}
	key := [2]int{int(math.Floor(x / idx.cellSize)), int(math.Floor(y / idx.cellSize))}
	idx.cells[key] = append(idx.cells[key], len(idx.circles)-1)
}

// anyNear reports whether any prop's anchor (a tree's trunk base, a rock's
// bottom centre) lies within radius of (x, y).
func (idx *foliageIndex) anyNear(x, y, radius float64) bool {
	return idx.forEachNear(x, y, radius+idx.queryPad, func(_ int, f *foliageCircle) bool {
		ay := f.y
		if f.trunkSortY > 0 {
			ay = f.trunkSortY
		}
		return math.Hypot(f.x-x, ay-y) < radius
	})
}

// OrePositions returns every ore rock in a stable order, so node ids stay the
// same between server starts.
func (m *Map) OrePositions() []OrePoint {
	if m == nil || m.foliage == nil {
		return nil
	}
	var out []OrePoint
	for _, c := range m.foliage.circles {
		if c.kind == foliageOre {
			out = append(out, OrePoint{X: c.x, Y: c.y, Ore: c.ore, Large: c.large})
		}
	}
	return out
}
