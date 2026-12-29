using UnityEngine;

public enum FootstepSurface : byte
{
    Stone = 0,
    Sandstone = 1,
    Sand = 2,
    Soil = 3,
    Grass = 4,
    Wood = 5,
    Metal = 6,
    Snow = 7,
    Ice = 8
}

public enum FootstepWeight : byte
{
    Auto = 0,
    Light = 1,
    Heavy = 2
}

/// <summary>
/// Holds normalized per-surface footstep and landing clip banks plus spatial mix settings.
/// </summary>
[CreateAssetMenu(fileName = "FootstepSettings", menuName = "Legacy/Audio/Footstep Settings")]
public sealed class FootstepSettings : ScriptableObject
{
    [System.Serializable]
    public sealed class SurfaceAudio
    {
        [Range(0f, 1.5f)] public float stepVolume = 1f;
        [Range(0f, 1.5f)] public float landVolume = 1.12f;
        public AudioClip[] stepClips;
        public AudioClip[] landClips;
        public AudioClip[] heavyStepClips;
        public AudioClip[] heavyLandClips;

        public AudioClip[] ResolveClips(bool isHeavy, bool isLanding)
        {
            if (isHeavy)
            {
                if (isLanding)
                {
                    if (heavyLandClips != null && heavyLandClips.Length > 0) return heavyLandClips;
                    if (heavyStepClips != null && heavyStepClips.Length > 0) return heavyStepClips;
                }
                else if (heavyStepClips != null && heavyStepClips.Length > 0)
                {
                    return heavyStepClips;
                }
            }

            if (isLanding && landClips != null && landClips.Length > 0)
                return landClips;

            return stepClips;
        }
    }

    [Header("Spatial & Mix")]
    [Range(0f, 1.5f)] public float playerVolume = 0.68f;
    [Range(0f, 1.5f)] public float aiVolume = 0.36f;
    [Min(0.5f)] public float playerMinDistance = 4.2f;
    [Min(1f)] public float playerMaxDistance = 22f;
    [Min(0.5f)] public float aiMinDistance = 3.5f;
    [Min(1f)] public float aiMaxDistance = 20f;
    [Range(0f, 0.25f)] public float pitchJitter = 0.035f;
    [Range(0f, 0.15f)] public float volumeJitter = 0.05f;

    [Header("Heavy / Armored Weight")]
    [Range(0.5f, 1.8f)] public float heavyVolumeScale = 1.15f;
    [Range(0.8f, 1.1f)] public float heavyPitchScale = 0.97f;

    [Header("Surfaces")]
    public SurfaceAudio stone = new SurfaceAudio();
    public SurfaceAudio sandstone = new SurfaceAudio();
    public SurfaceAudio sand = new SurfaceAudio();
    public SurfaceAudio soil = new SurfaceAudio();
    public SurfaceAudio grass = new SurfaceAudio();
    public SurfaceAudio wood = new SurfaceAudio();
    public SurfaceAudio metal = new SurfaceAudio();
    public SurfaceAudio snow = new SurfaceAudio();
    public SurfaceAudio ice = new SurfaceAudio();

    public SurfaceAudio ForSurface(FootstepSurface surface)
    {
        SurfaceAudio entry = surface switch
        {
            FootstepSurface.Sandstone => sandstone,
            FootstepSurface.Sand => sand,
            FootstepSurface.Soil => soil,
            FootstepSurface.Grass => grass,
            FootstepSurface.Wood => wood,
            FootstepSurface.Metal => metal,
            FootstepSurface.Snow => snow,
            FootstepSurface.Ice => ice,
            _ => stone,
        };
        return entry ?? stone;
    }

    /// <summary>
    /// Maps any voxel block ID from terrain, structures, or fragments to its footstep surface.
    /// </summary>
    public static FootstepSurface SurfaceForBlock(byte id)
    {
        switch (id)
        {
            case (byte)BlockID.IRON:
            case (byte)BlockID.TEMPLE_GOLD:
            case BLOCKS.ENGINE:
            case (byte)BlockID.PYLON_ALTAR:
            case (byte)BlockID.JUNGLE_BRONZE_DOME:
            case (byte)BlockID.JUNGLE_SHRINE_WINDOW:
            case (byte)BlockID.JUNGLE_AMBER_GOLD:
                return FootstepSurface.Metal;

            case BLOCKS.WOOD:
            case BLOCKS.WOODEN_PLANK:
            case BLOCKS.SIMPLE_WORKBENCH:
            case 101:
                return FootstepSurface.Wood;

            case (byte)BlockID.SAND_1:
            case (byte)BlockID.PYLON_SAND:
                return FootstepSurface.Sand;

            case 1:
            case 10:
            case (byte)BlockID.TOMB_MOSS:
            case (byte)BlockID.TOMB_IVY:
            case (byte)BlockID.SPRUCE:
            case (byte)BlockID.JUNGLE_MOSS_STONE:
            case (byte)BlockID.JUNGLE_FRIEZE_GOLD:
                return FootstepSurface.Grass;

            case (byte)BlockID.DESERT_DIRT_1:
            case (byte)BlockID.DESERT_DIRT_2:
            case (byte)BlockID.DESERT_DIRT_3:
                return FootstepSurface.Soil;

            case BLOCKS.GRAVEL:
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
                return FootstepSurface.Sandstone;

            case 50:
            case (byte)BlockID.SNOW:
            case 52:
            case (byte)BlockID.POWDER_SNOW:
            case (byte)BlockID.SNOWY_SPRUCE:
                return FootstepSurface.Snow;

            case (byte)BlockID.ICE_1:
            case (byte)BlockID.ICE_2:
            case (byte)BlockID.ICE_3:
            case 56:
            case 57:
            case 58:
            case (byte)BlockID.ICE_4:
            case (byte)BlockID.RIVER_ICE:
            case (byte)BlockID.ARCTIC_GLACIER_ICE:
                return FootstepSurface.Ice;

            default:
                return FootstepSurface.Stone;
        }
    }
}
