using System.IO;
using UnityEditor;
using UnityEngine;

namespace Legacy.Voxel
{
    // Keep Tiles.psd editable. Fill its vacant cells before compression,
    // so fragments and chunk meshes continue to share the same 16x16 atlas.
    sealed class TombTileImporter : AssetPostprocessor
    {
        const string Atlas = "Assets/Art/Tiles.psd";
        const string Inlay = "Assets/Art/TombTiles.png";
        const string Winter = "Assets/Art/WinterTiles.png";
        const string Pylons = "Assets/Art/PylonTiles.png";
        const string Arctic = "Assets/Art/ArcticTiles.png";
        const string JungleShrine = "Assets/Art/JungleShrineTiles.png";

        void OnPreprocessTexture()
        {
            if (assetPath != Atlas) return;
            context.DependsOnSourceAsset(Inlay);
            context.DependsOnSourceAsset(Winter);
            context.DependsOnSourceAsset(Pylons);
            context.DependsOnSourceAsset(Arctic);
            context.DependsOnSourceAsset(JungleShrine);
        }

        void OnPostprocessTexture(Texture2D texture)
        {
            if (assetPath != Atlas) return;
            Insert(texture, Inlay, 9, 12, 2, 2);
            Insert(texture, Winter, 11, 4, 4, 1);
            InsertPylons(texture);
            InsertArctic(texture);
            InsertJungleShrine(texture);
            texture.Apply(true, false);
        }

        void InsertPylons(Texture2D texture)
        {
            var tiles = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                int size = texture.width / 16;
                if (!tiles.LoadImage(File.ReadAllBytes(Pylons)) || tiles.width != 4 * size ||
                    tiles.height != 2 * size || texture.height != texture.width)
                {
                    context.LogImportError($"{Pylons} must cover 4x2 cells of the 16x16 block atlas.");
                    return;
                }

                // Top PNG row (srcY=1): PYLON_ASHLAR, PYLON_PAVING, PYLON_RIB, PYLON_FRIEZE
                CopyCell(tiles, 0, 1, texture, 12, 2, size);
                CopyCell(tiles, 1, 1, texture, 13, 2, size);
                CopyCell(tiles, 2, 1, texture, 11, 6, size);
                CopyCell(tiles, 3, 1, texture, 11, 7, size);

                // Bottom PNG row (srcY=0): PYLON_ALTAR, PYLON_LIMESTONE, CANYON_CARVED, PYLON_SAND
                CopyCell(tiles, 0, 0, texture, 14, 15, size);
                CopyCell(tiles, 1, 0, texture, 15, 14, size);
                CopyCell(tiles, 2, 0, texture, 15, 4, size);
                CopyCell(tiles, 3, 0, texture, 13, 0, size);
            }
            finally
            {
                Object.DestroyImmediate(tiles);
            }
        }

        void InsertArctic(Texture2D texture)
        {
            if (!File.Exists(Arctic))
                return;

            var tiles = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                int size = texture.width / 16;
                if (!tiles.LoadImage(File.ReadAllBytes(Arctic)) || tiles.width != 4 * size ||
                    tiles.height != size || texture.height != texture.width)
                {
                    context.LogImportError($"{Arctic} must cover 4x1 cells of the 16x16 block atlas.");
                    return;
                }

                // 4x1 strip: ARCTIC_GRANITE, ARCTIC_RUNE_STELE, ARCTIC_GLACIER_ICE, ARCTIC_FROST_PAVING
                CopyCell(tiles, 0, 0, texture, 10, 0, size);
                CopyCell(tiles, 1, 0, texture, 11, 0, size);
                CopyCell(tiles, 2, 0, texture, 12, 0, size);
                CopyCell(tiles, 3, 0, texture, 4, 6, size);
            }
            finally
            {
                Object.DestroyImmediate(tiles);
            }
        }

        void InsertJungleShrine(Texture2D texture)
        {
            if (!File.Exists(JungleShrine))
                return;

            var tiles = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                int size = texture.width / 16;
                if (!tiles.LoadImage(File.ReadAllBytes(JungleShrine)) || tiles.width != 4 * size ||
                    tiles.height != 2 * size || texture.height != texture.width)
                {
                    context.LogImportError($"{JungleShrine} must cover 4x2 cells of the 16x16 block atlas.");
                    return;
                }

                // 4x2 block pasted into unused BlockUVs slots (11..14, 10..11) without touching Tiles.psd.
                // Top PNG row (srcY=1): JUNGLE_MOSS_STONE, JUNGLE_CARVED_WALL, JUNGLE_FRIEZE_GOLD, JUNGLE_STEP_STONE
                // Bottom PNG row (srcY=0): JUNGLE_RUIN_STONE, JUNGLE_BRONZE_DOME, JUNGLE_SHRINE_WINDOW, JUNGLE_AMBER_GOLD
                texture.SetPixels32(11 * size, 10 * size, tiles.width, tiles.height, tiles.GetPixels32());
            }
            finally
            {
                Object.DestroyImmediate(tiles);
            }
        }

        static void CopyCell(Texture2D src, int srcCellX, int srcCellY, Texture2D dst, int dstCellX, int dstCellY, int size)
        {
            Color[] pixels = src.GetPixels(srcCellX * size, srcCellY * size, size, size);
            dst.SetPixels(dstCellX * size, dstCellY * size, size, size, pixels);
        }

        void Insert(Texture2D texture, string source, int x, int y, int width, int height)
        {
            var tiles = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                int size = texture.width / 16;
                if (!tiles.LoadImage(File.ReadAllBytes(source)) || tiles.width != width * size ||
                    tiles.height != height * size || texture.height != texture.width)
                {
                    context.LogImportError($"{source} must cover {width}x{height} cells of the 16x16 block atlas.");
                    return;
                }
                texture.SetPixels32(x * size, y * size, tiles.width, tiles.height, tiles.GetPixels32());
            }
            finally
            {
                Object.DestroyImmediate(tiles);
            }
        }
    }
}
