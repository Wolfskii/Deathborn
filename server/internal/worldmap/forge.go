package worldmap

import "math"

// The town forge: a public furnace and anvil just north of the spawn point in
// Starter Town. They are solid props in the foliage index like ore rocks; the
// client draws them from the station list in welcome and mirrors the collider
// numbers in client/Deathborn.Client/Rendering/WorldFoliage.cs (Station*).

// Station kinds.
const (
	StationFurnace = "furnace"
	StationAnvil   = "anvil"
)

// Offsets from the spawn point, in world px. Far enough north that a player
// standing on the spawn point is clear of both colliders.
var forgeLayout = []struct {
	kind   string
	dx, dy float64
}{
	{StationFurnace, -24, -36},
	{StationAnvil, 14, -32},
}

// Collider in world px from the station's anchor (bottom centre of its sprite,
// drawn at 1 world px per art px). Both sprites have their base 2 px above
// the anchor.
const (
	stationColliderBottomInset = 2.0
	stationColliderHalf        = 8.0
)

func stationColliderHeight(kind string) float64 {
	if kind == StationFurnace {
		return 8
	}
	return 6
}

// StationPoint is a forge station's anchor in world px.
type StationPoint struct {
	Kind string
	X, Y float64
}

func (m *Map) placeForge(idx *foliageIndex) {
	for _, s := range forgeLayout {
		x, y := m.DefaultSpawnX+s.dx, m.DefaultSpawnY+s.dy
		idx.circles = append(idx.circles, foliageCircle{
			kind:         foliageStation,
			x:            x,
			y:            y,
			station:      s.kind,
			squareHalf:   stationColliderHalf,
			squareHeight: stationColliderHeight(s.kind),
			squareBottom: y - stationColliderBottomInset,
			spriteLeft:   x - 16,
			spriteTop:    y - 32,
			spriteRight:  x + 16,
			spriteBottom: y,
		})
		key := [2]int{int(math.Floor(x / idx.cellSize)), int(math.Floor(y / idx.cellSize))}
		idx.cells[key] = append(idx.cells[key], len(idx.circles)-1)
	}
}

// ForgeStations returns the town furnace and anvil.
func (m *Map) ForgeStations() []StationPoint {
	if m == nil || m.foliage == nil {
		return nil
	}
	var out []StationPoint
	for _, c := range m.foliage.circles {
		if c.kind == foliageStation {
			out = append(out, StationPoint{Kind: c.station, X: c.x, Y: c.y})
		}
	}
	return out
}
