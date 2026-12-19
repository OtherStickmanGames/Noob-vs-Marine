using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public struct BlockUVS
{
    public int TextureX;
    public int TextureY;

    public int TextureXSide;
    public int TextureYSide;

    public int TextureXBottom;
    public int TextureYBottom;

    public BlockUVS(int tX, int tY, int sX, int sY, int bX, int bY)
    {
        TextureX = tX;
        TextureY = tY;
        TextureXSide = sX;
        TextureYSide = sY;
        TextureXBottom = bX;
        TextureYBottom = bY;
    }

    public BlockUVS(int tX, int tY, int sX, int sY)
    {
        TextureX = tX;
        TextureY = tY;
        TextureXSide = sX;
        TextureYSide = sY;
        TextureXBottom = tX;
        TextureYBottom = tY;
    }

    public BlockUVS(int tX, int tY)
    {
        TextureX = tX;
        TextureY = tY;
        TextureXSide = tX;
        TextureYSide = tY;
        TextureXBottom = tX;
        TextureYBottom = tY;
    }

    public static BlockUVS GetBlock(byte id)
    {
        switch (id)
        {
            case 1:
                return new BlockUVS(0, 15, 3, 15, 2, 15);
            case 2:// Камень
                return new BlockUVS(1, 15);
            case 3:// Булыжник
                return new BlockUVS(0, 14);
            case 4:
                return new BlockUVS(0, 0);
            case 5:
                return new BlockUVS(1, 1);
            case 6:// Угольная руда
                return new BlockUVS(2, 13);
            case 7:
                return new BlockUVS(4, 2);
            case 8:// Бревно
                return new BlockUVS(5, 14, 4, 14);
            case 9:
                return new BlockUVS(0, 2);
            case 10:// Листва
                return new BlockUVS(5, 12);
            case 11:// Доски
                return new BlockUVS(4, 15);
            case 12:// IRON BLOCK
                return new BlockUVS(0, 11);
            case 14:// STONE_BRICK_1 BLOCK
                return new BlockUVS(4, 13);
            case 30:// Железная руда
                return new BlockUVS(1, 13);
            case 31:// Селитра
                return new BlockUVS(15, 1);
            case 32:// Сера
                return new BlockUVS(15, 2);
            case 36:// Гравий
                return new BlockUVS(3, 14);
            case 88:// Engine
                return new BlockUVS(14, 6);
            case 90:// SAND_1
                return new BlockUVS(2, 14);
            case 91:// DESERET_DIRT_1
                return new BlockUVS(11, 1);
            case 92:// DESERET_DIRT_2 
                return new BlockUVS(11, 2);
            case 93:// DESERET_DIRT_3
                return new BlockUVS(12, 1);
            case 101:// Верстак
                return new BlockUVS(11, 13);
            case 102:// Печь
                return new BlockUVS(14, 12, 12, 13);
            case 50:
                return new BlockUVS(3, 11);
            case 51:
                return new BlockUVS(2, 11);
            case 52:
                return new BlockUVS(3, 11);
            case 53:
                return new BlockUVS(3, 11);
            case 54:
                return new BlockUVS(3, 11);
            case 55:
                return new BlockUVS(13, 3);
            case 56:
                return new BlockUVS(14, 3);
            case 57:
                return new BlockUVS(14, 2);
            case 58:
                return new BlockUVS(15, 3);
            case 59:
                return new BlockUVS(15, 2);
            case 60: // DESEERT_1 
                return new BlockUVS(9, 1);
            case 61: // DESEERT_2 
                return new BlockUVS(9, 2);
            case 62: // DESEERT_3 
                return new BlockUVS(10, 2);
            case 63: // DESEERT_DarK_1 
                return new BlockUVS(10, 1);
            case 70:// BADROCK
                return new BlockUVS(5, 13);
            case (byte)BlockID.TOMB_MOSS: return new BlockUVS(9, 13);
            case (byte)BlockID.TOMB_SEAL: return new BlockUVS(10, 13);
            case (byte)BlockID.TOMB_IVY: return new BlockUVS(9, 12);
            case (byte)BlockID.TOMB_SOUL: return new BlockUVS(10, 12);
            case (byte)BlockID.TOMB_SLATE: return new BlockUVS(1, 14);
            case (byte)BlockID.POWDER_SNOW: return new BlockUVS(11, 4);
            case (byte)BlockID.SPRUCE: return new BlockUVS(12, 4);
            case (byte)BlockID.SNOWY_SPRUCE: return new BlockUVS(11, 4, 13, 4, 12, 4);
            case (byte)BlockID.RIVER_ICE: return new BlockUVS(14, 4);
            case 72: // TEMPLE_SANDSTONE
                return new BlockUVS(0, 2);
            case 73: // TEMPLE_MAROON
                return new BlockUVS(0, 1);
            case 74: // TEMPLE_GOLD
                return new BlockUVS(7, 14);
            case 75: // TEMPLE_RUNE_OBSIDIAN
                return new BlockUVS(7, 4);
            case 76: // TEMPLE_BRAZIER
                return new BlockUVS(9, 9);
            case (byte)BlockID.PYLON_ASHLAR: return new BlockUVS(12, 2);
            case (byte)BlockID.PYLON_PAVING: return new BlockUVS(13, 2, 12, 2, 12, 2);
            case (byte)BlockID.PYLON_RIB: return new BlockUVS(12, 2, 11, 6, 12, 2);
            case (byte)BlockID.PYLON_FRIEZE: return new BlockUVS(1, 14, 11, 7, 1, 14);
            case (byte)BlockID.PYLON_ALTAR: return new BlockUVS(14, 15);
            case (byte)BlockID.PYLON_LIMESTONE: return new BlockUVS(15, 14);
            case (byte)BlockID.CANYON_CARVED: return new BlockUVS(15, 4);
            case (byte)BlockID.PYLON_SAND: return new BlockUVS(13, 0);
            case (byte)BlockID.ARCTIC_GRANITE: return new BlockUVS(10, 0);
            case (byte)BlockID.ARCTIC_RUNE_STELE: return new BlockUVS(10, 0, 11, 0, 10, 0);
            case (byte)BlockID.ARCTIC_GLACIER_ICE: return new BlockUVS(12, 0);
            case (byte)BlockID.ARCTIC_FROST_PAVING: return new BlockUVS(4, 6, 10, 0, 10, 0);
            case (byte)BlockID.JUNGLE_MOSS_STONE: return new BlockUVS(11, 11);
            case (byte)BlockID.JUNGLE_CARVED_WALL: return new BlockUVS(12, 11);
            case (byte)BlockID.JUNGLE_FRIEZE_GOLD: return new BlockUVS(11, 11, 13, 11, 12, 11);
            case (byte)BlockID.JUNGLE_STEP_STONE: return new BlockUVS(14, 11, 14, 11, 12, 11);
            case (byte)BlockID.JUNGLE_RUIN_STONE: return new BlockUVS(11, 10);
            case (byte)BlockID.JUNGLE_BRONZE_DOME: return new BlockUVS(12, 10);
            case (byte)BlockID.JUNGLE_SHRINE_WINDOW: return new BlockUVS(12, 10, 13, 10, 12, 10);
            case (byte)BlockID.JUNGLE_AMBER_GOLD: return new BlockUVS(14, 10);
        }

        return new BlockUVS(0, 15, 3, 15, 2, 15);
    }
}