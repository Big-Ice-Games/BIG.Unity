using BIG;
using UnityEngine;

namespace BIG.Unity
{
    /// <summary>
    /// Tile grid -> isometric world mapping for classic 2:1 diamond tiles.
    /// Convention: tile sprites use a pivot on the floor-diamond centre and a PPU equal
    /// to the tile pixel width, so one tile is 1 x 0.5 world units and every sprite for
    /// a tile is placed at the same world point.
    /// +X (east) goes screen right-up, +Y (north) goes screen left-up.
    /// </summary>
    public static class IsoProjection
    {
        public const float HALF_TILE_X = 0.5f;
        public const float HALF_TILE_Y = 0.25f;

        /// <summary> Sorting granularity per (x+y) step; leaves room for biasing movers between rows. </summary>
        private const int ORDER_PER_ROW = 10;

        public static Vector3 TileToWorld(in IntVector2 tile)
            => new Vector3((tile.X - tile.Y) * HALF_TILE_X, (tile.X + tile.Y) * HALF_TILE_Y, 0f);

        public static Vector3 TileToWorld(in FloatVector2 tile)
            => new Vector3((tile.X - tile.Y) * HALF_TILE_X, (tile.X + tile.Y) * HALF_TILE_Y, 0f);

        /// <summary> Painter's order for static tile objects (walls, doors, props). </summary>
        public static int SortingOrder(in IntVector2 tile) => -(tile.X + tile.Y) * ORDER_PER_ROW;

        /// <summary> Painter's order for movers; +1 bias wins ties against the tile they stand on. </summary>
        public static int MoverSortingOrder(in FloatVector2 tile)
            => -Mathf.RoundToInt((tile.X + tile.Y) * ORDER_PER_ROW) + 1;
    }
}
