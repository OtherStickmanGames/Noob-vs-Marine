using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class Pool : MonoBehaviour
{
    //[Header("Booms")]
    [SerializeField] AudioSource boomSoundPrefab;
    [SerializeField] AudioSource grenkaLandedPrefab;
    [SerializeField] AudioSource soundPrefab; 

    [Space]

    [SerializeField] ParticleSystem hitStoneEffectPrefab;
    [SerializeField] ParticleSystem explosionPrefab;

    static private ObjectPool<AudioSource> boomSoundPool;
    static private ObjectPool<AudioSource> grenkaLandedSoundPool;
    static private ObjectPool<AudioSource> soundsPool;
    static private ObjectPool<ParticleSystem> hitStoneEffectsPool;
    static private ObjectPool<ParticleSystem> explossionEffectsPool;


    private void Start()
    {
        boomSoundPool = new ObjectPool<AudioSource>(boomSoundPrefab, 30, transform);
        grenkaLandedSoundPool = new ObjectPool<AudioSource>(grenkaLandedPrefab, 10, transform);
        soundsPool = new ObjectPool<AudioSource>(soundPrefab, 30, transform);
        hitStoneEffectsPool = new ObjectPool<ParticleSystem>(hitStoneEffectPrefab, 60, transform);
        explossionEffectsPool = new ObjectPool<ParticleSystem>(explosionPrefab, 15, transform);
    }

    static ObjectPool<Projectile> shots;
    public static void WarmShots(Projectile prefab)
    {
        shots ??= new ObjectPool<Projectile>(prefab, 48, ShotFeedback.Instance.transform);
    }

    public static Projectile GetShot(Vector3 pos)
    {
        return shots.Get(pos);
    }

    void Awake() => shots = null;

    static int boomAudioProirity;
    public static AudioSource GetBoomSound(Vector3 pos)
    {
        var boom = boomSoundPool.Get(pos);
        boomAudioProirity = 120;
        boom.priority = Random.Range(boomAudioProirity - 8, boomAudioProirity + 8);
        return boom;
    }

    public static AudioSource GetGrenkaLandedSound(Vector3 pos)
    {
        return grenkaLandedSoundPool.Get(pos);
    }

    static AudioSource sound;
    public static AudioSource GetSound(AudioClip audio, Vector3 pos)
    {
        sound = soundsPool.Get(pos);
        sound.clip = audio;
        return sound;
    }

    static ParticleSystem particleEffect;
    public static ParticleSystem GetEffect(Vector3 pos)
    {
        particleEffect = hitStoneEffectsPool.Get(pos);
        return particleEffect;
    }

    public static ParticleSystem GetExplossion(Vector3 pos)
    {
        return explossionEffectsPool.Get(pos);
    }
}


// Основной класс ObjectPool
public class ObjectPool<T> where T : Component
{
    private readonly T prefab;                // Префаб для клонирования объектов
    private readonly Transform parent;        // Родитель для иерархии объектов
    private readonly List<T> pool = new List<T>(); // Хранилище неактивных объектов

    public ObjectPool(T prefab, int initialSize, Transform parent = null)
    {
        this.prefab = prefab;
        this.parent = parent;

        // Инициализируем пул определенным количеством объектов
        for (int i = 0; i < initialSize; i++)
        {
            T obj = CreateObject();
            obj.gameObject.SetActive(false);
            pool.Add(obj);
        }
    }

    public T Get(Vector3 position)
    {
        var obj = Get();
        obj.transform.position = position;
        return obj;
    }

    // Получаем объект из пула
    public T Get()
    {
        foreach (T obj in pool)
        {
            if (!obj.gameObject.activeInHierarchy)
            {
                obj.gameObject.SetActive(true);
                return obj;
            }
        }

        // Если нет доступных объектов, создаем новый
        T newObj = CreateObject();
        pool.Add(newObj);
        return newObj;
    }

    // Возвращаем объект обратно в пул
    public void ReturnToPool(T obj)
    {
        obj.gameObject.SetActive(false);
    }

    // Внутренний метод для создания объектов
    private T CreateObject()
    {
        T obj = Object.Instantiate(prefab, parent);
        return obj;
    }
}

