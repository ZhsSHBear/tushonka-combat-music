using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using UnityEngine;
using UnityEngine.Networking;

namespace TushonkaCombatMusic
{
    /// <summary>
    /// Динамическая боевая музыка.
    ///   Спокойно — тишина.
    ///   Бой      — бот тебя видит и/или стреляет, или по тебе попали: музыка на полную.
    ///   Поиск    — после боя ты спрятался, бот тебя не видит, но всё ещё ищет: тихо и глухо.
    ///   Отбой    — никто больше не ищет: музыка плавно затухает.
    /// </summary>
    [BepInPlugin("com.zhssh.tushonkacombatmusic", "Tushonka Combat Music", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        private enum State { Calm, Combat, Search }

        private static readonly Dictionary<string, AudioType> AudioExt = new Dictionary<string, AudioType>
        {
            [".ogg"] = AudioType.OGGVORBIS,
            [".mp3"] = AudioType.MPEG,
            [".wav"] = AudioType.WAV,
        };

        // урон, который означает бой (кровотечение, падение и т.п. — не бой)
        private static readonly HashSet<EDamageType> CombatDamage = new HashSet<EDamageType>
        {
            EDamageType.Bullet, EDamageType.Sniper, EDamageType.Melee, EDamageType.Explosion,
            EDamageType.GrenadeFragment, EDamageType.Btr, EDamageType.Artillery, EDamageType.ThermobaricExplosion,
        };

        // --- настройки (F12) ---
        private ConfigEntry<bool> _enabled;
        private ConfigEntry<float> _volume;
        private ConfigEntry<int> _searchVolumePercent;
        private ConfigEntry<bool> _muffleInSearch;
        private ConfigEntry<bool> _spotStartsCombat;
        private ConfigEntry<float> _maxDistance;
        private ConfigEntry<float> _combatHold;
        private ConfigEntry<float> _searchTimeout;
        private ConfigEntry<float> _fadeIn;
        private ConfigEntry<float> _fadeOut;
        private ConfigEntry<bool> _showDebug;
        private ConfigEntry<KeyboardShortcut> _testKey;

        private readonly List<string> _tracks = new List<string>();
        private readonly System.Random _rng = new System.Random();
        private string _lastTrack;

        private AudioSource _audio;
        private AudioLowPassFilter _lowPass;
        private bool _loading;
        private AudioClip _next;           // заранее загруженный следующий трек
        private float _currentVolume;

        private Player _player;
        private State _state = State.Calm;
        private State? _forced;            // тестовый режим по горячей клавише
        private bool _engaged;             // был бой — значит, «поиск» имеет смысл
        private float _lastContact = -999f;
        private float _lastHunted = -999f;
        private float _nextScan;
        private string _reason = "";
        private int _huntingBots;
        private float _nearestHunter = -1f;

        private string MusicRoot => Path.Combine(Path.GetDirectoryName(Info.Location) ?? BepInEx.Paths.PluginPath, "music");

        private void Awake()
        {
            _enabled = Config.Bind("1. General", "Enabled", true, "Turn combat music on or off.");
            _volume = Config.Bind("1. General", "Volume", 0.6f,
                new ConfigDescription("Combat music volume.", new AcceptableValueRange<float>(0f, 1f)));
            _searchVolumePercent = Config.Bind("2. Search", "Volume while hiding (%)", 25,
                new ConfigDescription("Music volume when you're in cover and enemies are looking for you.", new AcceptableValueRange<int>(0, 100)));
            _muffleInSearch = Config.Bind("2. Search", "Muffle while hiding", true,
                "Make the music sound muffled (like through a wall) while enemies are looking for you.");
            _searchTimeout = Config.Bind("2. Search", "How long enemies search (seconds)", 45f,
                new ConfigDescription("After this long without seeing you, an enemy counts as 'lost you'.", new AcceptableValueRange<float>(5f, 300f)));
            _spotStartsCombat = Config.Bind("3. Combat", "Start when an enemy spots you", true,
                "On: music starts as soon as an enemy sees you. Off: only when shots are fired at you or you get hit.");
            _maxDistance = Config.Bind("3. Combat", "Max enemy distance (m)", 250f,
                new ConfigDescription("Enemies farther than this are ignored.", new AcceptableValueRange<float>(20f, 1000f)));
            _combatHold = Config.Bind("3. Combat", "Keep combat music (seconds)", 15f,
                new ConfigDescription("How long full combat music keeps going after the last contact.", new AcceptableValueRange<float>(3f, 120f)));
            _fadeIn = Config.Bind("4. Fades", "Fade in (seconds)", 1.5f,
                new ConfigDescription("", new AcceptableValueRange<float>(0.1f, 10f)));
            _fadeOut = Config.Bind("4. Fades", "Fade out (seconds)", 5f,
                new ConfigDescription("", new AcceptableValueRange<float>(0.1f, 30f)));
            _showDebug = Config.Bind("5. Debug", "Show debug info", false,
                "Shows the current music state and why, in the top left corner.");
            _testKey = Config.Bind("5. Debug", "Test states", new KeyboardShortcut(KeyCode.M, KeyCode.LeftControl),
                "Cycles Combat -> Search -> Calm -> automatic. Works in menus too.");

            Directory.CreateDirectory(Path.Combine(MusicRoot, "combat"));
            ScanTracks();
        }

        private void ScanTracks()
        {
            _tracks.Clear();
            var dir = Path.Combine(MusicRoot, "combat");
            if (Directory.Exists(dir))
                _tracks.AddRange(Directory.GetFiles(dir).Where(f => AudioExt.ContainsKey(Path.GetExtension(f).ToLowerInvariant())));
            Logger.LogInfo($"Found {_tracks.Count} combat track(s) in {dir}");
        }

        // ------------------------------------------------------------ главный цикл

        private void Update()
        {
            if (_testKey.Value.IsDown())
            {
                _forced = _forced == null ? State.Combat
                        : _forced == State.Combat ? State.Search
                        : _forced == State.Search ? (State?)State.Calm
                        : null;
                Logger.LogInfo($"Test state: {(_forced?.ToString() ?? "automatic")}");
            }

            var now = Time.time;
            TrackPlayer();

            if (Time.unscaledTime >= _nextScan)
            {
                _nextScan = Time.unscaledTime + 0.25f;
                ScanBots(now);
            }

            _state = _forced ?? DecideState(now);
            ApplyAudio();
        }

        /// <summary>Следим за своим игроком: новый рейд — новый игрок, подписка на попадания.</summary>
        private void TrackPlayer()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = world is HideoutGameWorld ? null : world?.MainPlayer;
            if (ReferenceEquals(player, _player)) return;

            if (_player != null) _player.BeingHitAction -= OnBeingHit;
            _player = player;
            if (_player != null) _player.BeingHitAction += OnBeingHit;

            // новый рейд или выход из рейда — всё с чистого листа
            _engaged = false;
            _lastContact = _lastHunted = -999f;

            // зашли в рейд — сразу, пока спокойно, грузим первый трек, чтобы бой начался без задержки
            if (_player != null && _enabled.Value && !ClipAlive(_next) && !_loading)
                StartCoroutine(LoadNext(playWhenReady: false));
        }

        private void OnBeingHit(DamageInfo damage, EBodyPart part, float value)
        {
            if (!CombatDamage.Contains(damage.DamageType)) return;
            _lastContact = Time.time;
            _reason = $"hit by {damage.DamageType}";
        }

        /// <summary>Смотрим память всех ботов: кто из них держит нас целью, видит ли, стреляет ли.</summary>
        private void ScanBots(float now)
        {
            _huntingBots = 0;
            _nearestHunter = -1f;
            if (_player == null || !_player.HealthController.IsAlive) return;

            var world = Singleton<GameWorld>.Instance;
            var myId = _player.ProfileId;

            foreach (var p in world.AllAlivePlayersList)
            {
                if (p == null || ReferenceEquals(p, _player) || !p.IsAI) continue;
                var bot = p.AIData?.BotOwner;
                if (bot == null || bot.IsDead) continue;

                var goal = bot.Memory?.GoalEnemy;
                if (goal == null || goal.ProfileId != myId) continue;
                if (goal.Distance > _maxDistance.Value) continue;

                var shotRecently = now - goal.PersonalLastShootTime < 3f;
                var hitRecently = now - goal.LastDoHitTime < 3f;
                var sees = goal.IsVisible;

                if (shotRecently || hitRecently || (sees && _spotStartsCombat.Value))
                {
                    _lastContact = now;
                    _reason = hitRecently ? $"{bot.Profile?.Nickname} hit you"
                            : shotRecently ? $"{bot.Profile?.Nickname} shoots at you"
                            : $"{bot.Profile?.Nickname} sees you";
                }

                // «ищет»: держит нас целью и видел (или узнал о нас) не слишком давно
                var lastKnown = Mathf.Max(goal.TimeLastSeen, goal.AddTime);
                if (sees || now - lastKnown < _searchTimeout.Value)
                {
                    _huntingBots++;
                    if (_nearestHunter < 0f || goal.Distance < _nearestHunter) _nearestHunter = goal.Distance;
                }
            }

            if (_huntingBots > 0) _lastHunted = now;
        }

        private State DecideState(float now)
        {
            if (_player == null || !_player.HealthController.IsAlive)
            {
                _engaged = false;
                return State.Calm;
            }

            if (now - _lastContact < _combatHold.Value)
            {
                _engaged = true;
                return State.Combat;
            }

            // «поиск» только после боя: иначе музыка выдавала бы, что тебя кто-то ищет
            if (_engaged && now - _lastHunted < 1f) return State.Search;

            _engaged = false;
            return State.Calm;
        }

        // ------------------------------------------------------------ звук

        private void ApplyAudio()
        {
            var playing = _enabled.Value && _state != State.Calm && _tracks.Count > 0;
            var target = !playing ? 0f
                       : _state == State.Combat ? _volume.Value
                       : _volume.Value * _searchVolumePercent.Value / 100f;

            // плавная громкость: вверх за fadeIn, вниз за fadeOut
            var fade = target > _currentVolume ? _fadeIn.Value : _fadeOut.Value;
            var step = Time.unscaledDeltaTime * Mathf.Max(_volume.Value, 0.05f) / Mathf.Max(fade, 0.05f);
            _currentVolume = Mathf.MoveTowards(_currentVolume, target, step);

            if (_currentVolume <= 0f && target <= 0f)
            {
                if (_audio != null && _audio.isPlaying) _audio.Stop();
                return;
            }

            EnsureAudioSource();
            _audio.volume = _currentVolume;

            // «глухо, как через стену»: срезаем верха в режиме поиска
            var cutoff = _state == State.Search && _muffleInSearch.Value ? 700f : 22000f;
            _lowPass.cutoffFrequency = Mathf.Lerp(_lowPass.cutoffFrequency, cutoff, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 4f));

            // трек закончился (или ещё не начат) — следующий из плейлиста.
            // Если следующий уже загружен заранее — стартуем мгновенно, без загрузки в момент боя.
            if (target > 0f && !_audio.isPlaying)
            {
                if (ClipAlive(_next)) StartTrack(_next);
                else if (!_loading) StartCoroutine(LoadNext(playWhenReady: true));
            }
        }

        private static bool ClipAlive(AudioClip clip) => clip != null && clip.samples > 0;

        /// <summary>
        /// Грузит следующий трек СЖАТЫМ: распаковка идёт по ходу проигрывания, а не целиком в одном кадре
        /// (полная распаковка 3-минутного mp3 — это ~40 МБ за кадр и статтер).
        /// </summary>
        private IEnumerator LoadNext(bool playWhenReady)
        {
            if (_tracks.Count == 0) yield break;
            _loading = true;
            try
            {
                var choices = _tracks.Count > 1 ? _tracks.Where(t => t != _lastTrack).ToList() : _tracks;
                var path = choices[_rng.Next(choices.Count)];
                _lastTrack = path;

                using (var req = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri,
                           AudioExt[Path.GetExtension(path).ToLowerInvariant()]))
                {
                    var handler = (DownloadHandlerAudioClip)req.downloadHandler;
                    handler.compressed = true;
                    handler.streamAudio = false;

                    yield return req.SendWebRequest();
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        Logger.LogWarning($"Can't load {path}: {req.error}");
                        _tracks.Remove(path);
                        yield break;
                    }

                    var clip = DownloadHandlerAudioClip.GetContent(req);
                    if (!ClipAlive(clip))
                    {
                        Logger.LogWarning($"Empty audio in {path}");
                        _tracks.Remove(path);
                        yield break;
                    }

                    clip.name = Path.GetFileName(path);
                    if (_next != null && _next != clip && (_audio == null || _audio.clip != _next)) Destroy(_next);
                    _next = clip;
                }
            }
            finally
            {
                _loading = false;
            }

            if (playWhenReady && _audio != null && !_audio.isPlaying && ClipAlive(_next)) StartTrack(_next);
        }

        private void StartTrack(AudioClip clip)
        {
            EnsureAudioSource();
            var old = _audio.clip;
            _audio.clip = clip;
            _audio.loop = _tracks.Count == 1; // один трек — крутим по кругу
            _audio.Play();
            _next = null;
            if (old != null && old != clip) Destroy(old);
            Logger.LogInfo($"Playing {clip.name} ({clip.length:0}s)");

            // пока играет этот — заранее грузим следующий
            if (_tracks.Count > 1 && !_loading) StartCoroutine(LoadNext(playWhenReady: false));
        }

        /// <summary>Источник звука создаём по требованию: игра сносит объекты, созданные до главного меню.</summary>
        private void EnsureAudioSource()
        {
            if (_audio != null) return;
            var go = new GameObject("TushonkaCombatMusicAudio");
            DontDestroyOnLoad(go);
            _audio = go.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _audio.priority = 0;
            _audio.ignoreListenerPause = true;
            _lowPass = go.AddComponent<AudioLowPassFilter>();
            _lowPass.cutoffFrequency = 22000f;
            _lowPass.lowpassResonanceQ = 1f;
        }

        // ------------------------------------------------------------ отладка

        private void OnGUI()
        {
            if (!_showDebug.Value) return;
            var track = _audio != null && _audio.clip != null ? _audio.clip.name : "-";
            var text = $"Combat Music: {_state}{(_forced != null ? " (test)" : "")}\n" +
                       $"reason: {_reason}\n" +
                       $"hunting bots: {_huntingBots}{(_nearestHunter >= 0 ? $", nearest {_nearestHunter:0} m" : "")}\n" +
                       $"volume: {_currentVolume:0.00}  track: {track}\n" +
                       $"tracks found: {_tracks.Count}";
            GUI.color = Color.black;
            GUI.Label(new Rect(11, 11, 600, 120), text);
            GUI.color = Color.white;
            GUI.Label(new Rect(10, 10, 600, 120), text);
        }
    }
}
