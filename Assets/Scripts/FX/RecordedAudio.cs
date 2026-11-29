using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// "Name it and it works" (Nov 28): recorded sounds dropped into Resources replace the code-made ones, no wiring.
///   Resources/Sfx/Kinds/{SfxKind}.wav           → replaces that synthesised sound everywhere (e.g. Kinds/Explosion.wav)
///   Resources/Sfx/Abilities/{AbilityId}_Use.wav → an ability's use sound (its particles still play; the code-made
///                                                 sound is skipped). Also _Hit, _Loop, _End for abilities that ask.
///   Resources/Sfx/Announcer/{Line}.wav          → announcer lines (<see cref="Announcer"/>; silent until recorded)
///   Resources/Music/{ModeKey}/*.mp3             → that mode's in-match playlist instead of the default (AudioManager)
/// Variations: add _2, _3… to the name (Explosion_2.wav); one is picked at random each time. Any format Unity imports
/// (wav, ogg, mp3). Looked up once and cached; a missing file costs nothing.
/// </summary>
public static class RecordedAudio
{
    private static readonly Dictionary<string, AudioClip[]> cache = new();

    /// <summary>A recorded clip for <paramref name="path"/> (a Resources path without extension), or null. Variations
    /// named path_2, path_3… are picked at random.</summary>
    public static AudioClip Get(string path)
    {
        if (!cache.TryGetValue(path, out var clips))
        {
            var found = new List<AudioClip>();
            var first = Resources.Load<AudioClip>(path);
            if (first != null) found.Add(first);
            for (int i = 2; i < 16; i++)
            {
                var more = Resources.Load<AudioClip>($"{path}_{i}");
                if (more == null) break;
                found.Add(more);
            }
            cache[path] = clips = found.ToArray();
        }
        return clips.Length == 0 ? null : clips[Random.Range(0, clips.Length)];
    }

    public static AudioClip Kind(SfxKind kind) => Get("Sfx/Kinds/" + kind);
    public static AudioClip Ability(string id, string moment) => Get($"Sfx/Abilities/{id}_{moment}");

    /// <summary>Plays an ability's recorded <paramref name="moment"/> (Use, Hit, End…) if there is one: in 3D at
    /// <paramref name="at"/>, or flat on the user's own screen. False when nothing is recorded.</summary>
    public static bool PlayAbility(string id, string moment, Vector3 at, bool mine, float volume = 1f, float range = 45f)
    {
        var clip = Ability(id, moment);
        if (clip == null) return false;
        if (mine) Sfx.ClipHere(clip, volume);
        else Sfx.ClipAt(clip, at, volume, range);
        return true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => cache.Clear();
}

/// <summary>
/// Announcer lines (Nov 28): each moment asks for Resources/Sfx/Announcer/{Line}; nothing plays until Justin records
/// it. Flat, for the local player. Lines: Countdown3, Countdown2, Countdown1, Go, HuntersReleased, Tagged, LastHider,
/// BombPlanted, BombDefused, RoundOver, Victory, Defeat, RoundWin, RoundLose, LevelUp, DoubleKill, TripleKill, Rampage.
/// </summary>
public static class Announcer
{
    private static float lastAt = -10f;

    public static void Play(string line, float volume = 1f)
    {
        var clip = RecordedAudio.Get("Sfx/Announcer/" + line);
        if (clip == null) return;
        if (Time.unscaledTime - lastAt < 0.25f) return;   // Never two lines on top of each other
        lastAt = Time.unscaledTime;
        Sfx.ClipHere(clip, volume);
    }
}
