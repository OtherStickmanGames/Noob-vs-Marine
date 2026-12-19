using UnityEngine;

public sealed class BlockImpactSettings : ScriptableObject
{
    [System.Serializable]
    public sealed class Surface
    {
        [Header("Fragments")]
        [Range(0, 24)] public int count = 7;
        [Range(.01f, .24f)] public float radius = .15f;
        public Vector3 proportions = Vector3.one;
        [Range(1, 55)] public float speed = 39;
        [Range(.1f, 2)] public float lifetime = .55f;
        [Range(1, 70)] public float gravity = 54;
        [Range(.1f, 15)] public float drag = .47f;
        [Range(.1f, 3)] public float spin = 1;
        [Tooltip("Four pieces of the struck face separate before tumbling away.")]
        public bool splitFace;

        [Header("Dust and light")]
        public Color dustColor = Color.gray;
        [Range(0, 10)] public int dustDensity = 5;
        [Range(.2f, 2)] public float dustRadius = 1;
        [Range(.1f, 1.5f)] public float dustLifetime = .36f;
        public Color flashColor = Color.white;
        [Range(0, 20)] public int sparks = 8;

        [Header("Spatial sound")]
        [Range(0, 1)] public float volume = .8f;
        public AudioClip[] clips;
    }

    public Surface stone, metal, wood, sand, soil, sandstone, snow, ice;
    [Tooltip("Used when the hit surface cannot be removed. Fragments are never emitted.")]
    public Surface indestructible;

    // Use terrain IDs here. Legacy mechanical parts reuse the numbers 90–92.
    public Surface ForBlock(byte id)
    {
        switch (id)
        {
            case 0:
            case (byte)BlockID.BADROCK:
                return indestructible;
            case (byte)BlockID.IRON:
            case (byte)BlockID.TEMPLE_GOLD:
            case BLOCKS.ENGINE:
            case (byte)BlockID.PYLON_ALTAR:
                return metal;
            case BLOCKS.WOOD:
            case BLOCKS.WOODEN_PLANK:
            case 101:
                return wood;
            case (byte)BlockID.SAND_1:
            case (byte)BlockID.PYLON_SAND:
                return sand;
            case 1:
            case 10:
            case (byte)BlockID.TOMB_MOSS:
            case (byte)BlockID.TOMB_IVY:
            case (byte)BlockID.SPRUCE:
            case (byte)BlockID.DESERT_DIRT_1:
            case (byte)BlockID.DESERT_DIRT_2:
            case (byte)BlockID.DESERT_DIRT_3:
                return soil;
            case (byte)BlockID.DESERT_1:
            case (byte)BlockID.DESERT_2:
            case (byte)BlockID.DESERT_3:
            case (byte)BlockID.DARK_DESERT_1:
            case (byte)BlockID.TEMPLE_SANDSTONE:
            case (byte)BlockID.TEMPLE_MAROON:
            case (byte)BlockID.PYLON_ASHLAR:
            case (byte)BlockID.PYLON_PAVING:
            case (byte)BlockID.PYLON_RIB:
            case (byte)BlockID.PYLON_FRIEZE:
            case (byte)BlockID.PYLON_LIMESTONE:
            case (byte)BlockID.CANYON_CARVED:
                return sandstone;
            case 50:
            case (byte)BlockID.SNOW:
            case 52:
            case (byte)BlockID.POWDER_SNOW:
            case (byte)BlockID.SNOWY_SPRUCE:
                return snow;
            case (byte)BlockID.ICE_1:
            case (byte)BlockID.ICE_2:
            case (byte)BlockID.ICE_3:
            case 56:
            case 57:
            case 58:
            case (byte)BlockID.ICE_4:
            case (byte)BlockID.RIVER_ICE:
            case (byte)BlockID.ARCTIC_GLACIER_ICE:
                return ice;
            default:
                return stone; // Includes cobble, brick, gravel, ore, slate, granite and frost paving.
        }
    }
}
