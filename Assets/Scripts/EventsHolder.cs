using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

public static class EventsHolder
{
    public class PlayerMineSpawned : UnityEvent<Character> { }

    public static PlayerMineSpawned onPlayerMineSpawned = new PlayerMineSpawned();

    //======================================================================

    public class PlayerSpawned : UnityEvent<Character> { }

    public static PlayerSpawned onPlayerAnySpawned = new PlayerSpawned();

    //======================================================================

    public class AISpawned : UnityEvent<PathfinderAgent> { }

    public static AISpawned aiSpawned = new AISpawned();

    //======================================================================

    public class AIAnniged : UnityEvent<PathfinderAgent> { }

    public static AIAnniged aiAnniged = new AIAnniged();

    //======================================================================

    public class CharacterAnniged : UnityEvent<Character> { }

    public static CharacterAnniged characterAnniged = new CharacterAnniged();

    //======================================================================

    public class WorldGenerated : UnityEvent { }

    public static WorldGenerated onWorldGenerated = new WorldGenerated();

    //======================================================================
}
