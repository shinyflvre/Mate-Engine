using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using MateEngine.Mmd;
using UnityEngine.Networking;
using System.Threading.Tasks;

namespace CustomDancePlayer
{
    public class AvatarDanceHandler : MonoBehaviour
    {
        [Header("UI")]
        public Button playButton;
        public Button stopButton;
        public Button prevButton;
        public Button nextButton;
        public Slider progressSlider;
        public Button speedButton;
        public TMP_Text speedText;
        public TMP_Text playingNowText;
        public TMP_Text playTimeText;
        public TMP_Text maxPlayTimeText;
        public TMP_Text authorText;

        [Header("UI Fallback")]
        public bool useFallbackFont = false;
        public Text playingNowFallbackText;
        public Text authorFallbackText;

        [Header("Sound")]
        public AudioSource audioSource;
        public Slider volumeSlider;

        [Header("Animator")]
        public string danceLayerName = "Dance Layer";
        public string danceStateName = "Custom Dance";
        public string placeholderClipName = "CUSTOM_DANCE";
        public string customDancingParam = "isCustomDancing";
        public string waitingParam = "isWaitingForDancing";

        [Header("List UI")]
        public Transform contentObject;
        public GameObject prefab;
        public Button songPlayButton;

        [Header("Sources")]
        public string streamingSubfolder = "CustomDances";
        public string modsFolderName = "Mods";

        [Header("Sync")]
        public bool enableSync = true;
        public string syncFileName = "avatar_dance_play_bus.json";
        public float pollInterval = 0.05f;
        public double leadSeconds = 1.5;

        [Serializable]
        class BusCmd
        {
            public int v;
            public string cmd;
            public string sid;
            public string title;
            public int index;
            public double atUtc;
            public double writeUtc;
            public int speedIndex;
            public float seconds;
        }

        AnimationClip placeholderClipCached;
        AnimationClip vmdPlaceholder;
        VmdPlayback vmdPlayback;
        PmxPhysics secondaryMotion;
        UnityWebRequest pendingAudio;
        Coroutine playRoutine;
        bool autoNextScheduled;

        Animator animator;
        Animator lastAnimator;
        RuntimeAnimatorController defaultController;
        AnimatorOverrideController overrideController;
        int layerIndex = -1;
        int stateHash = 0;
        int currentIndex = -1;

        string defaultPlayingNowText = "";
        string defaultPlayTimeText = "";
        string defaultMaxPlayTimeText = "";
        string defaultAuthorText = "";
        const string unknownAuthorLabel = "Author: Unknown";

        float currentTotalSeconds = 0f;
        static readonly float[] Speeds = { 1f, 1.25f, 1.5f, 2f };
        static readonly int DanceTime = Animator.StringToHash("customDanceTime");
        int speedIndex;
        float Speed => Speeds[speedIndex];
        bool hasDanceTime;
        double clockStart;
        float clockOffset;
        bool scrubbing;
        float? seekPreview;
        double motionStamp = -1;
        float motionTime;
        bool audioStarted;
        bool CanSeek => isPlaying && currentTotalSeconds > 0f && !holdDuringTransition && !guardActive;
        bool HasAudio => audioSource != null && audioSource.clip != null;
        bool isPlaying = false;
        List<int> filteredQueue = null;
        bool holdDuringTransition;
        bool pendingStop;


        class DanceEntry
        {
            public string id;
            public string path;
            public string bundlePath;
            public AnimationClip clip;
            public AudioClip audio;
            public VmdSong vmd;
            public VmdMotion motion;
            public AssetBundle bundle;
            public bool fromME;
            public string extractedDir;
            public string author;
            public string stableId;
        }

        [Serializable]
        class DanceMeta
        {
            public string songName;
            public string songAuthor;
            public string mmdAuthor;
            public float songLength;
            public string placeholderClipName;
        }

        readonly List<DanceEntry> entries = new();
        readonly Dictionary<string, DanceEntry> byId = new(StringComparer.OrdinalIgnoreCase);
        DanceEntry loadedEntry = null;

        class PooledItem
        {
            public GameObject go;
            public TMP_Text titleTMP;
            public TMP_Text authorTMP;
            public Text titleFB;
            public Text authorFB;
            public Button button;
        }

        readonly List<PooledItem> uiPool = new();

        string busPath;
        int lastSeenV = -1;
        Mutex leaderMutex;
        bool isLeader;
        Coroutine scheduledCo;
        bool guardActive;
        double guardUntilUtc;
        bool animatorFrozen;
        float animatorPrevSpeed = 1f;
        readonly List<Button> tempDisabled = new();
        float storedSliderValue = -1f;
        float storedAudioVolume = -1f;
        bool followerMuted;

        void Awake()
        {
            if (!useFallbackFont)
            {
                if (playingNowText != null) defaultPlayingNowText = playingNowText.text;
                if (authorText != null) defaultAuthorText = string.IsNullOrWhiteSpace(authorText.text) ? unknownAuthorLabel : authorText.text;
            }
            else
            {
                if (playingNowFallbackText != null) defaultPlayingNowText = playingNowFallbackText.text;
                if (authorFallbackText != null) defaultAuthorText = string.IsNullOrWhiteSpace(authorFallbackText.text) ? unknownAuthorLabel : authorText.text;
            }
            if (playTimeText != null) defaultPlayTimeText = playTimeText.text;
            if (maxPlayTimeText != null) defaultMaxPlayTimeText = maxPlayTimeText.text;
            BindUI();

            var dir = Path.Combine(Application.persistentDataPath, "Sync");
            try { Directory.CreateDirectory(dir); } catch { }
            busPath = Path.Combine(dir, syncFileName);
            TryAcquireLeader();
        }

        IEnumerator Start()
        {
            if (audioSource == null) EnsureAudioSource();
            yield return null;
            FindAvatarSmart();
            LoadAllSources();
            BuildListUI();
            if (entries.Count > 0 && currentIndex < 0) currentIndex = 0;
            UpdatePlayingNowLabel(null);
            UpdateAuthorLabel(null);
            UpdateTimeLabels(0f, 0f);
        }

        void OnEnable()
        {
            if (isPlaying && HasAudio) audioSource.pitch = Speed;
            if (enableSync)
            {
                if (leaderMutex == null) TryAcquireLeader();
                StartCoroutine(Poll());
                StartCoroutine(LeaderAutoNextWatcher());
            }
        }

        bool IsOnDanceState()
        {
            if (animator == null) return false;
            if (layerIndex < 0) layerIndex = animator.GetLayerIndex(danceLayerName);
            var st = animator.GetCurrentAnimatorStateInfo(layerIndex);
            return st.shortNameHash == stateHash;
        }

        bool IsFullyInWaiting()
        {
            if (animator == null) return false;
            if (layerIndex < 0) layerIndex = animator.GetLayerIndex(danceLayerName);
            return !IsOnDanceState() && !animator.IsInTransition(layerIndex) &&
                   HasBool(waitingParam) && animator.GetBool(waitingParam);
        }

        void PauseAudio() { if (audioSource != null) try { audioSource.Pause(); } catch { } }
        void ResumeAudio() { if (audioSource != null && audioSource.clip != null) try { audioSource.Play(); } catch { } }

        void OnDisable()
        {
            if (scheduledCo != null) { StopCoroutine(scheduledCo); scheduledCo = null; }
            StopAllCoroutines();
            CancelPendingAudio();
            if (pendingStop) StopAndUnload();
            if (scrubbing && HasAudio && !holdDuringTransition) audioSource.UnPause();
            scrubbing = false;
            seekPreview = null;
            if (isPlaying && audioSource != null) audioSource.pitch = 1f;
            ReleaseLeader();
            UnfreezeAnimator();
            guardActive = false;
            ReenableAll();
        }

        void Update()
        {
            RefreshAnimatorIfChanged();

            bool dancingOn = animator != null && HasBool(customDancingParam) && animator.GetBool(customDancingParam);
            if (isPlaying && !dancingOn && !holdDuringTransition) StopAndUnload();

            if (progressSlider != null)
            {
                progressSlider.interactable = CanSeek;
                if (scrubbing && !progressSlider.isActiveAndEnabled) scrubbing = false;
            }
            if (!CanSeek)
            {
                scrubbing = false;
                seekPreview = null;
            }
            else if (!scrubbing && seekPreview.HasValue)
            {
                // Commit once on release, including a simple click or keyboard step.
                float seconds = seekPreview.Value;
                seekPreview = null;
                SeekTo(seconds);
                BroadcastPosition(seconds);
            }

            float elapsed = GetPlaybackTime();
            float total = isPlaying ? currentTotalSeconds : 0f;
            if (progressSlider != null)
                progressSlider.SetValueWithoutNotify(total > 0f ? elapsed / total : 0f);
            UpdateTimeLabels(elapsed, total);

            if (CanSeek)
            {
                if (HasAudio && audioSource.isPlaying) audioStarted = true;
                SampleDance(GetMotionTime());
                if (!(enableSync && isLeader) && AtEnd(elapsed, 0.05f)) TryAutoNext();
            }

            if (guardActive)
            {
                if (UtcNow() < guardUntilUtc) EnforceHold();
                else guardActive = false;
            }
        }

        void BindUI()
        {
            if (playButton != null) playButton.onClick.AddListener(OnPlayClicked);
            if (stopButton != null) stopButton.onClick.AddListener(OnStopClicked);
            if (prevButton != null) prevButton.onClick.AddListener(OnPrevClicked);
            if (nextButton != null) nextButton.onClick.AddListener(OnNextClicked);
            if (songPlayButton != null) songPlayButton.onClick.AddListener(OnPlayClicked);
            if (speedButton != null) speedButton.onClick.AddListener(CycleSpeed);
            SetSpeed(0);
            if (progressSlider != null)
            {
                progressSlider.interactable = false;
                progressSlider.onValueChanged.AddListener(PreviewSeek);
                var events = progressSlider.gameObject.AddComponent<EventTrigger>();
                var down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
                down.callback.AddListener(e =>
                {
                    if (!CanSeek || ((PointerEventData)e).button != PointerEventData.InputButton.Left) return;
                    scrubbing = true;
                    PauseAudio();
                    PreviewSeek(progressSlider.normalizedValue);
                });
                var up = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
                up.callback.AddListener(e =>
                {
                    if (((PointerEventData)e).button == PointerEventData.InputButton.Left) scrubbing = false;
                });
                events.triggers.Add(down);
                events.triggers.Add(up);
            }
        }

        void PreviewSeek(float value)
        {
            if (!CanSeek) return;
            float seconds = Mathf.Clamp01(value) * currentTotalSeconds;
            motionStamp = -1;
            if (secondaryMotion) secondaryMotion.ResetPose();
            seekPreview = seconds;
            SampleDance(seconds);
            UpdateTimeLabels(seconds, currentTotalSeconds);
        }

        void SeekTo(float seconds)
        {
            motionStamp = -1;
            seconds = Mathf.Clamp(seconds, 0f, currentTotalSeconds);
            clockOffset = seconds;
            clockStart = Time.unscaledTimeAsDouble;
            if (HasAudio)
            {
                var clip = audioSource.clip;
                int sample = Mathf.RoundToInt(seconds * clip.frequency);
                audioSource.timeSamples = Mathf.Clamp(sample, 0, clip.samples - 1);
                audioSource.UnPause();
            }
            SampleDance(seconds);
            if (secondaryMotion) secondaryMotion.ResetPose();
        }

        // Motion time drives only Custom Dance. The face converter reads the same
        // clock, and unrelated layers and idle states keep their normal speed.
        void SampleDance(float seconds)
        {
            var clip = GetCurrentClip();
            if (!animator || !clip || clip.length <= 0f) return;
            float normalized = Mathf.Clamp01(seconds / clip.length);
            if (hasDanceTime) animator.SetFloat(DanceTime, normalized);
            else if (layerIndex >= 0 && IsOnDanceState() && !animator.IsInTransition(layerIndex))
                animator.Play(0, layerIndex, normalized);
        }

        void CycleSpeed()
        {
            SetSpeed((speedIndex + 1) % Speeds.Length);
            if (CanSeek && !seekPreview.HasValue) BroadcastPosition(GetPlaybackTime());
        }

        void SetSpeed(int index)
        {
            // Rebase the silent-clip clock at the old rate before changing it.
            clockOffset = GetPlaybackTime();
            clockStart = Time.unscaledTimeAsDouble;
            speedIndex = Mathf.Clamp(index, 0, Speeds.Length - 1);
            if (speedText != null)
                speedText.text = Speed.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "X";
            if (isPlaying && HasAudio) audioSource.pitch = Speed;
        }

        bool AtEnd(float seconds, float tolerance)
        {
            return CanSeek && !seekPreview.HasValue && !scrubbing &&
                   (seconds >= currentTotalSeconds - tolerance ||
                    (HasAudio && audioStarted && !audioSource.isPlaying && !AudioListener.pause && audioSource.timeSamples == 0));
        }

        void ResetPlayback()
        {
            motionStamp = -1;
            ReleaseDanceFace();
            if (secondaryMotion) secondaryMotion.ResetPose();
            isPlaying = false;
            pendingStop = false;
            holdDuringTransition = false;
            playRoutine = null;
            audioStarted = false;
            scrubbing = false;
            seekPreview = null;
            currentTotalSeconds = 0f;
            if (audioSource != null) audioSource.pitch = 1f;
            if (progressSlider != null)
            {
                progressSlider.SetValueWithoutNotify(0f);
                progressSlider.interactable = false;
            }
        }

        void OnPlayClicked()
        {
            SetWaiting(true);
            SetDancing(false);
            if (enableSync && isLeader)
            {
                int idx = ResolvePlayableIndex();
                var e = idx >= 0 && idx < entries.Count ? entries[idx] : null;
                double at = UtcNow() + leadSeconds;
                guardActive = true;
                guardUntilUtc = at;
                EnforceHold();
                ScheduleLocal(() => TryPlayByStableIdOrFallback(e != null ? e.stableId : null, idx, e != null ? e.id : null), at);
                Broadcast("PlayByStableId", e != null ? e.stableId : null, idx, e != null ? e.id : null, at);
                return;
            }
            TryPlayCurrentOrFirst();
        }

        void OnListItemClicked(int idx)
        {
            SetWaiting(true);
            SetDancing(false);
            if (enableSync && isLeader)
            {
                var e = idx >= 0 && idx < entries.Count ? entries[idx] : null;
                double at = UtcNow() + leadSeconds;
                guardActive = true;
                guardUntilUtc = at;
                EnforceHold();
                ScheduleLocal(() => TryPlayByStableIdOrFallback(e != null ? e.stableId : null, idx, e != null ? e.id : null), at);
                Broadcast("PlayByStableId", e != null ? e.stableId : null, idx, e != null ? e.id : null, at);
                return;
            }
            currentIndex = idx;
            PlayIndex(idx);
        }

        void OnNextClicked()
        {
            SetWaiting(true);
            SetDancing(false);
            int target = NextIndexForManual(true);
            if (enableSync && isLeader)
            {
                var e = target >= 0 && target < entries.Count ? entries[target] : null;
                double at = UtcNow() + leadSeconds;
                guardActive = true;
                guardUntilUtc = at;
                EnforceHold();
                ScheduleLocal(() => TryPlayByStableIdOrFallback(e != null ? e.stableId : null, target, e != null ? e.id : null), at);
                Broadcast("PlayByStableId", e != null ? e.stableId : null, target, e != null ? e.id : null, at);
                return;
            }
            if (target >= 0) PlayIndex(target);
        }
        void OnPrevClicked()
        {
            SetWaiting(true);
            SetDancing(false);
            int target = NextIndexForManual(false);
            if (enableSync && isLeader)
            {
                var e = target >= 0 && target < entries.Count ? entries[target] : null;
                double at = UtcNow() + leadSeconds;
                guardActive = true;
                guardUntilUtc = at;
                EnforceHold();
                ScheduleLocal(() => TryPlayByStableIdOrFallback(e != null ? e.stableId : null, target, e != null ? e.id : null), at);
                Broadcast("PlayByStableId", e != null ? e.stableId : null, target, e != null ? e.id : null, at);
                return;
            }
            if (target >= 0) PlayIndex(target);
        }

        void OnStopClicked()
        {
            SetDancing(false);
            SetWaiting(false);
            if (enableSync && isLeader)
            {
                double at = UtcNow();
                ScheduleLocal(() => { TryStopPlay(); }, at);
                Broadcast("StopPlay", null, -1, null, at);
                return;
            }
            StopPlay();
        }

        int ResolvePlayableIndex()
        {
            if (filteredQueue != null && filteredQueue.Count > 0)
            {
                if (currentIndex >= 0 && filteredQueue.Contains(currentIndex)) return currentIndex;
                return filteredQueue[0];
            }
            return currentIndex < 0 ? 0 : currentIndex;
        }

        void EnsureAudioSource()
        {
            var soundFX = GameObject.Find("SoundFX");
            if (soundFX == null) soundFX = new GameObject("SoundFX");
            var t = soundFX.transform.Find("CustomDanceAudio");
            GameObject go = t ? t.gameObject : new GameObject("CustomDanceAudio");
            if (!t) go.transform.SetParent(soundFX.transform, false);
            audioSource = go.GetComponent<AudioSource>();
            if (audioSource == null) audioSource = go.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.loop = false;
            audioSource.spatialBlend = 0f;
            audioSource.volume = 0.25f;
        }

        void FindAvatarSmart()
        {
            Animator found = null;
            var loader = FindFirstObjectByType<VRMLoader>();
            if (loader != null)
            {
                var current = loader.GetCurrentModel();
                if (!current) current = loader.mainModel;
                if (current != null) found = current.GetComponentsInChildren<Animator>(true).FirstOrDefault(a => a && a.gameObject.activeInHierarchy);
            }
            if (found == null)
            {
                var modelParent = GameObject.Find("Model");
                if (modelParent != null) found = modelParent.GetComponentsInChildren<Animator>(true).FirstOrDefault(a => a && a.gameObject.activeInHierarchy);
            }
            if (found == null)
            {
                var all = GameObject.FindObjectsByType<Animator>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                found = all.FirstOrDefault(a => a && a.isActiveAndEnabled);
            }
            BindAnimator(found);
        }

        void BindAnimator(Animator found)
        {
            if (found != animator)
            {
                if (animator && overrideController && animator.runtimeAnimatorController == overrideController)
                {
                    SetDancing(false);
                    SetWaiting(false);
                    animator.runtimeAnimatorController = defaultController;
                }
                ReleaseDanceFace();
                if (overrideController) Destroy(overrideController);
                animator = found;
                secondaryMotion = animator ? animator.GetComponent<PmxPhysics>() : null;
                motionStamp = -1;
                lastAnimator = animator;
                defaultController = animator != null ? animator.runtimeAnimatorController : null;
                layerIndex = animator != null ? animator.GetLayerIndex(danceLayerName) : -1;
                stateHash = Animator.StringToHash(danceStateName);
                hasDanceTime = false;
                overrideController = null;
                placeholderClipCached = null;
            }
        }

        // The loader may switch avatars mid-song. Rebind the existing clock and
        // motion without reloading the bundle or starting the music over.
        public void AvatarChanged(GameObject model)
        {
            if (!model) return;
            var target = model.GetComponentInChildren<Animator>();
            if (!target || target == animator) return;
            UnfreezeAnimator();
            BindAnimator(target);
            if (!isPlaying || loadedEntry == null || holdDuringTransition) return;
            if (!EnsureAnimatorReady() || !ApplyMotion(loadedEntry)) { StopAndUnload(); return; }
            SetWaiting(false);
            SetDancing(true);
            if (layerIndex >= 0) animator.Play(danceStateName, layerIndex, 0f);
            SampleDance(GetPlaybackTime());
        }

        void RefreshAnimatorIfChanged()
        {
            RuntimeAnimatorController expected = overrideController != null ? overrideController : defaultController;
            if (animator == null || !animator.isActiveAndEnabled || animator != lastAnimator || animator.runtimeAnimatorController != expected)
            {
                FindAvatarSmart();
            }
        }

        void LoadAllSources()
        {
            foreach (var e in entries)
                if (e != loadedEntry) UnloadEntry(e);
            entries.Clear();
            byId.Clear();

            var files = new List<string>();

            string streamDir = Path.Combine(Application.streamingAssetsPath, streamingSubfolder);
            if (Directory.Exists(streamDir)) files.AddRange(Directory.GetFiles(streamDir, "*", SearchOption.AllDirectories));

            string modsDir = Path.Combine(Application.persistentDataPath, modsFolderName);
            Directory.CreateDirectory(modsDir);
            files.AddRange(Directory.GetFiles(modsDir, "*", SearchOption.AllDirectories));

            for (int i = 0; i < files.Count; i++)
            {
                string f = files[i];
                string ext = Path.GetExtension(f);
                if (string.IsNullOrEmpty(ext)) continue;

                if (ext.Equals(".unity3d", StringComparison.OrdinalIgnoreCase))
                    TryAddUnity3D(f);
                else if (ext.Equals(".me", StringComparison.OrdinalIgnoreCase))
                    TryAddME(f);
            }

            foreach (var song in VmdSong.Discover(files))
            {
                ulong workshopId = MmdWorkshop.DanceId(song.MotionPath, modsDir);
                if (!IsModEnabled(MmdWorkshop.DanceKey(workshopId, song.Title))) continue;
                string id = song.Title;
                if (byId.ContainsKey(id)) id += workshopId != 0 ? " (" + workshopId + ")" :
                    " (" + Path.GetFileName(Path.GetDirectoryName(song.MotionPath)) + ")";
                string label = id;
                for (int n = 2; byId.ContainsKey(id); ++n) id = label + " " + n;
                // Different songs may share exactly the same motion and use
                // different soundtracks. The list key is unique across folders.
                var e = new DanceEntry { id = id, path = song.MotionPath, vmd = song,
                    stableId = MmdWorkshop.DanceKey(workshopId, "vmd:" + id), author = "MMD · VMD" };
                entries.Add(e);
                byId[id] = e;
            }
            entries.Sort((a, b) => string.Compare(a.id, b.id, StringComparison.OrdinalIgnoreCase));
        }

        void TryAddUnity3D(string path)
        {
            string id = Path.GetFileNameWithoutExtension(path);
            if (!IsModEnabled(id)) return;
            if (byId.ContainsKey(id)) return;

            var e = new DanceEntry
            {
                id = id,
                path = path,
                bundlePath = path,
                clip = null,
                audio = null,
                bundle = null,
                fromME = false,
                extractedDir = null,
                author = unknownAuthorLabel
            };
            entries.Add(e);
            byId[id] = e;
        }

        void TryAddME(string mePath)
        {
            string id = Path.GetFileNameWithoutExtension(mePath);
            if (!IsModEnabled(id)) return;
            if (byId.ContainsKey(id)) return;

            string cacheRoot = Path.Combine(Application.temporaryCachePath, "ME_Cache");
            Directory.CreateDirectory(cacheRoot);
            string dst = Path.Combine(cacheRoot, id);

            bool needExtract = true;
            try
            {
                if (Directory.Exists(dst))
                {
                    DateTime srcTime = File.GetLastWriteTimeUtc(mePath);
                    DateTime dstTime = Directory.GetLastWriteTimeUtc(dst);
                    if (dstTime >= srcTime) needExtract = false;
                    else Directory.Delete(dst, true);
                }
                if (needExtract)
                {
                    ZipFile.ExtractToDirectory(mePath, dst);
                    Directory.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(mePath));
                }
            }
            catch { return; }

            string metaA = Path.Combine(dst, "dance_meta.json");
            string metaB = Path.Combine(dst, "dance.json");
            bool isDance = File.Exists(metaA) || File.Exists(metaB);
            if (!isDance) return;

            string bundlePath = Directory.GetFiles(dst, "*.bundle", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath)) return;

            string author = unknownAuthorLabel;
            string metaPath = File.Exists(metaA) ? metaA : metaB;
            if (File.Exists(metaPath))
            {
                try
                {
                    var json = File.ReadAllText(metaPath);
                    var meta = JsonUtility.FromJson<DanceMeta>(json);
                    string cand = null;
                    if (!string.IsNullOrWhiteSpace(meta.songAuthor)) cand = meta.songAuthor;
                    else if (!string.IsNullOrWhiteSpace(meta.mmdAuthor)) cand = meta.mmdAuthor;
                    if (!string.IsNullOrWhiteSpace(cand)) author = "Author: " + cand;
                }
                catch { }
            }

            var e = new DanceEntry
            {
                id = id,
                path = mePath,
                bundlePath = bundlePath,
                clip = null,
                audio = null,
                bundle = null,
                fromME = true,
                extractedDir = dst,
                author = author,
                stableId = "sha1:" + ComputeFileSha1(bundlePath)
            };
            entries.Add(e);
            byId[id] = e;
        }

        string ComputeFileSha1(string path)
        {
            try
            {
                using (var s = File.OpenRead(path))
                using (var sha1 = SHA1.Create())
                {
                    var h = sha1.ComputeHash(s);
                    return BitConverter.ToString(h).Replace("-", "").ToLowerInvariant();
                }
            }
            catch { return null; }
        }

        public string GetCurrentStableId() => loadedEntry != null ? loadedEntry.stableId : null;

        public bool PlayByStableId(string stableId)
        {
            if (string.IsNullOrEmpty(stableId)) return false;
            int idx = entries.FindIndex(e => string.Equals(e.stableId, stableId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            return PlayIndex(idx);
        }

        void BuildListUI()
        {
            if (contentObject == null || prefab == null) return;

            if (uiPool.Count == 0)
            {
                for (int i = contentObject.childCount - 1; i >= 0; i--)
                    Destroy(contentObject.GetChild(i).gameObject);
            }

            while (uiPool.Count < entries.Count)
            {
                var go = Instantiate(prefab, contentObject);
                var item = new PooledItem
                {
                    go = go,
                    titleTMP = FindChildByName<TMP_Text>(go.transform, "Title"),
                    authorTMP = FindChildByName<TMP_Text>(go.transform, "Author"),
                    titleFB = FindChildByName<Text>(go.transform, "TitleFallback"),
                    authorFB = FindChildByName<Text>(go.transform, "AuthorFallback"),
                    button = FindChildByName<Button>(go.transform, "Button")
                };
                if (item.button == null)
                {
                    var allButtons = go.GetComponentsInChildren<Button>(true);
                    if (allButtons != null && allButtons.Length > 0) item.button = allButtons[0];
                }
                go.SetActive(false);
                uiPool.Add(item);
            }

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var item = uiPool[i];

                if (useFallbackFont && (item.titleFB != null || item.authorFB != null))
                {
                    if (item.titleFB != null) { item.titleFB.text = e.id; item.titleFB.gameObject.SetActive(true); }
                    if (item.authorFB != null) { item.authorFB.text = string.IsNullOrWhiteSpace(e.author) ? unknownAuthorLabel : e.author; item.authorFB.gameObject.SetActive(true); }
                    if (item.titleTMP != null) item.titleTMP.gameObject.SetActive(false);
                    if (item.authorTMP != null) item.authorTMP.gameObject.SetActive(false);
                }
                else
                {
                    if (item.titleTMP != null) { item.titleTMP.text = e.id; item.titleTMP.gameObject.SetActive(true); }
                    if (item.authorTMP != null) { item.authorTMP.text = string.IsNullOrWhiteSpace(e.author) ? unknownAuthorLabel : e.author; item.authorTMP.gameObject.SetActive(true); }
                    if (item.titleFB != null) item.titleFB.gameObject.SetActive(false);
                    if (item.authorFB != null) item.authorFB.gameObject.SetActive(false);
                }

                if (item.button != null)
                {
                    item.button.onClick.RemoveAllListeners();
                    int idx = i;
                    item.button.onClick.AddListener(() => OnListItemClicked(idx));
                }

                item.go.SetActive(true);
            }

            for (int i = entries.Count; i < uiPool.Count; i++)
                uiPool[i].go.SetActive(false);

            ListVersion++;
        }

        T FindChildByName<T>(Transform root, string name) where T : Component
        {
            if (root == null || string.IsNullOrEmpty(name)) return null;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t.GetComponent<T>();
            return null;
        }

        void PlayPrev()
        {
            if (entries.Count == 0) return;
            if (filteredQueue == null || filteredQueue.Count == 0)
            {
                currentIndex = currentIndex <= 0 ? entries.Count - 1 : currentIndex - 1;
            }
            else
            {
                int pos = filteredQueue.IndexOf(currentIndex);
                currentIndex = pos < 0 ? filteredQueue[filteredQueue.Count - 1]
                                       : (pos == 0 ? filteredQueue[filteredQueue.Count - 1] : filteredQueue[pos - 1]);
            }
            PlayIndex(currentIndex);
        }

        void PlayNext()
        {
            if (entries.Count == 0) return;
            if (filteredQueue == null || filteredQueue.Count == 0)
            {
                currentIndex = (currentIndex + 1) % entries.Count;
            }
            else
            {
                int pos = filteredQueue.IndexOf(currentIndex);
                currentIndex = pos < 0 ? filteredQueue[0] : filteredQueue[(pos + 1) % filteredQueue.Count];
            }
            PlayIndex(currentIndex);
        }

        bool EnsureAnimatorReady()
        {
            RefreshAnimatorIfChanged();
            if (animator == null) return false;

            if (defaultController == null) defaultController = animator.runtimeAnimatorController;
            if (layerIndex < 0) layerIndex = animator.GetLayerIndex(danceLayerName);
            if (stateHash == 0) stateHash = Animator.StringToHash(danceStateName);

            if (overrideController == null && defaultController != null)
            {
                // Unity snapshots the current renderer values when it binds a
                // controller. A live blink must not become the new default.
                ResetMMDBlendShapes();
                overrideController = new AnimatorOverrideController(defaultController);
                animator.runtimeAnimatorController = overrideController;
                hasDanceTime = animator.parameters.Any(p =>
                    p.type == AnimatorControllerParameterType.Float && p.nameHash == DanceTime);
            }

            if (placeholderClipCached == null && defaultController != null)
            {
                placeholderClipCached = FindPlaceholderClip(defaultController, placeholderClipName);
                if (placeholderClipCached != null && overrideController != null)
                    overrideController[placeholderClipName] = placeholderClipCached;
            }

            return true;
        }

        AnimationClip FindPlaceholderClip(RuntimeAnimatorController ctrl, string name)
        {
            if (ctrl == null) return null;
            var clips = ctrl.animationClips;
            return clips.FirstOrDefault(c => c != null && c.name == name);
        }

        void CancelPendingAudio()
        {
            if (pendingAudio == null) return;
            pendingAudio.Dispose();
            pendingAudio = null;
        }

        IEnumerator LoadVmd(DanceEntry e)
        {
            if (e.motion != null) yield break;
            var task = Task.Run(e.vmd.Read);
            while (!task.IsCompleted) yield return null;
            if (task.IsFaulted || task.IsCanceled)
            {
                Debug.LogWarning("[VMD] " + e.id + ": " + task.Exception?.GetBaseException().Message);
                yield break;
            }

            // A missing/invalid soundtrack should not prevent motion-only playback.
            if (e.vmd.AudioPath != null)
            {
                try
                {
                    pendingAudio = e.vmd.OpenAudio();
                    pendingAudio.SendWebRequest();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[VMD] " + ex.Message);
                    CancelPendingAudio();
                }
                while (pendingAudio != null && !pendingAudio.isDone) yield return null;
                if (pendingAudio != null)
                {
                    if (pendingAudio.result == UnityWebRequest.Result.Success)
                        e.audio = DownloadHandlerAudioClip.GetContent(pendingAudio);
                    else Debug.LogWarning("[VMD] " + pendingAudio.error);
                    CancelPendingAudio();
                }
            }
            e.motion = task.Result;
        }

        bool ApplyMotion(DanceEntry e)
        {
            if (!overrideController || !placeholderClipCached) return false;
            if (vmdPlayback) vmdPlayback.Clear();
            ResetMMDBlendShapes();
            if (e.vmd != null)
            {
                if (e.motion == null) return false;
                if (!vmdPlayback) vmdPlayback = gameObject.AddComponent<VmdPlayback>();
                if (!vmdPlaceholder) vmdPlaceholder = new AnimationClip { name = "VMD Pose" };
                overrideController[placeholderClipName] = vmdPlaceholder;
                var converter = GetComponent<AvatarDanceShapeConverter>();
                if (converter) converter.ForceReset();
                vmdPlayback.Bind(this, animator, e.motion);
            }
            else overrideController[placeholderClipName] = e.clip != null ? e.clip : placeholderClipCached;
            if (secondaryMotion) secondaryMotion.ResetPose();
            return true;
        }

        public bool PlayIndex(int index)
        {
            if (entries.Count == 0 || index < 0 || index >= entries.Count) return false;
            if (!EnsureAnimatorReady()) return false;
            if (playRoutine != null) StopCoroutine(playRoutine);
            CancelPendingAudio();
            pendingStop = false;
            playRoutine = StartCoroutine(SmoothPlayFlow(entries[index]));
            return true;
        }

        IEnumerator SmoothPlayFlow(DanceEntry e)
        {
            holdDuringTransition = true;
            UnfreezeAnimator();
            PauseAudio();
            SetDancing(false);
            SetWaiting(true);

            float timeout = 2f;
            float t0 = Time.unscaledTime;
            while (!IsFullyInWaiting() && Time.unscaledTime - t0 < timeout)
                yield return null;

            if (loadedEntry != null && loadedEntry != e)
            {
                // Both .me archives and .unity3d can contain a bundle named
                // dance.bundle. Unity requires its old handle to be closed first.
                if (overrideController && placeholderClipCached)
                    overrideController[placeholderClipName] = placeholderClipCached;
                ReleaseDanceFace();
                if (audioSource) { audioSource.Stop(); audioSource.clip = null; }
                UnloadEntry(loadedEntry);
                loadedEntry = null;
                isPlaying = false;
                StartCoroutine(UnloadUnusedAssetsRoutine());
            }
            if (e.vmd != null)
            {
                yield return LoadVmd(e);
                if (e.motion == null)
                {
                    SetWaiting(false);
                    UnfreezeAnimator();
                    holdDuringTransition = false;
                    StopAndUnload();
                    yield break;
                }
            }
            else if (e.bundle == null)
            {
                string bp = string.IsNullOrEmpty(e.bundlePath) ? e.path : e.bundlePath;
                e.bundle = AssetBundle.LoadFromFile(bp);
                if (e.bundle == null) { UnfreezeAnimator(); holdDuringTransition = false; StopAndUnload(); yield break; }
            }
            if (e.bundle != null)
            {
                if (e.clip == null) e.clip = e.bundle.LoadAllAssets<AnimationClip>().FirstOrDefault();
                if (e.audio == null) e.audio = e.bundle.LoadAllAssets<AudioClip>().FirstOrDefault();
            }

            if (!EnsureAnimatorReady()) { UnfreezeAnimator(); holdDuringTransition = false; yield break; }

            if (placeholderClipCached == null) placeholderClipCached = FindPlaceholderClip(defaultController, placeholderClipName);
            if (!ApplyMotion(e)) { UnfreezeAnimator(); holdDuringTransition = false; StopAndUnload(); yield break; }

            if (audioSource == null) EnsureAudioSource();
            if (audioSource != null)
            {
                audioSource.Stop();
                audioSource.clip = e.audio;
                audioSource.pitch = Speed;
                if (e.audio != null) audioSource.timeSamples = 0;
                audioSource.loop = false;
            }

            currentTotalSeconds = e.audio != null ? e.audio.length :
                e.motion != null ? Mathf.Max(e.motion.Duration, 1f / VmdMotion.FramesPerSecond) :
                e.clip != null ? e.clip.length : 0f;
            clockStart = Time.unscaledTimeAsDouble;
            clockOffset = 0f;
            seekPreview = null;
            scrubbing = false;
            audioStarted = false;
            autoNextScheduled = false;
            isPlaying = true;

            currentIndex = entries.IndexOf(e);
            loadedEntry = e;
            SampleDance(0f);
            UpdatePlayingNowLabel(e.id);
            UpdateAuthorLabel(e.author);
            UpdateTimeLabels(0f, currentTotalSeconds);

            SetWaiting(false);
            SetDancing(true);
            UnfreezeAnimator();
            ResumeAudio();

            holdDuringTransition = false;
            playRoutine = null;
        }



        void StopAndUnload()
        {
            if (audioSource != null)
            {
                try { audioSource.Stop(); } catch { }
                try { if (audioSource.clip != null) audioSource.clip.UnloadAudioData(); } catch { }
                audioSource.clip = null;
            }

            if (animator != null)
            {
                SetDancing(false);
                SetWaiting(false);
                // Remove the outgoing pose while its curve bindings still exist.
                // Otherwise Unity can write the paused frame back after the swap.
                if (isPlaying && animator.isActiveAndEnabled && animator.isInitialized &&
                    layerIndex >= 0 && (IsOnDanceState() || (animator.IsInTransition(layerIndex) &&
                        animator.GetNextAnimatorStateInfo(layerIndex).shortNameHash == stateHash)))
                {
                    int idle = Animator.StringToHash(danceLayerName + ".Idle");
                    if (animator.HasState(layerIndex, idle))
                    {
                        animator.Play(idle, layerIndex, 0f);
                        animator.Update(0f);
                    }
                }
                if (isPlaying) ResetMMDBlendShapes();
                if (overrideController != null && placeholderClipCached != null)
                    overrideController[placeholderClipName] = placeholderClipCached;
            }

            ResetPlayback();
            UnloadEntry(loadedEntry);
            loadedEntry = null;
            UpdatePlayingNowLabel(null);
            UpdateAuthorLabel(null);
            UpdateTimeLabels(0f, 0f);
            if (isActiveAndEnabled) StartCoroutine(UnloadUnusedAssetsRoutine());
        }

        public void StopPlay()
        {
            if (playRoutine != null) StopCoroutine(playRoutine);
            CancelPendingAudio();
            guardActive = false;
            pendingStop = true;
            if (!isActiveAndEnabled || !EnsureAnimatorReady())
            {
                StopAndUnload();
                return;
            }
            playRoutine = StartCoroutine(SmoothStopFlow());
        }
        IEnumerator SmoothStopFlow()
        {
            holdDuringTransition = true;
            bool frozen = animator.speed == 0f || scrubbing;
            UnfreezeAnimator();
            PauseAudio();
            StopFaceDrivers();
            SetWaiting(false);
            SetDancing(false);

            // A paused Animator cannot finish its transition or restore its
            // animated defaults. Detach the clip immediately in that case.
            float deadline = Time.unscaledTime + 2f;
            while (!frozen && animator && animator.isActiveAndEnabled && animator.speed > 0f &&
                   (Time.timeScale > 0f || animator.updateMode == AnimatorUpdateMode.UnscaledTime) &&
                   IsOnDanceState() && Time.unscaledTime < deadline)
                yield return null;
            StopAndUnload();
        }

        void UnloadEntry(DanceEntry e)
        {
            if (e == null) return;
            if (e.vmd != null && e.audio) Destroy(e.audio);
            e.motion = null;
            try { if (e.bundle != null) e.bundle.Unload(true); } catch { }
            e.bundle = null;
            e.clip = null;
            e.audio = null;
        }

        void UpdatePlayingNowLabel(string nameOrNull)
        {
            if (useFallbackFont && playingNowFallbackText != null)
            {
                playingNowFallbackText.text = string.IsNullOrEmpty(nameOrNull) ? defaultPlayingNowText : nameOrNull;
                if (playingNowText != null) playingNowText.text = "";
                return;
            }
            if (playingNowText != null) playingNowText.text = string.IsNullOrEmpty(nameOrNull) ? defaultPlayingNowText : nameOrNull;
        }

        void UpdateAuthorLabel(string authorOrNull)
        {
            if (useFallbackFont && authorFallbackText != null)
            {
                if (string.IsNullOrWhiteSpace(authorOrNull))
                {
                    authorFallbackText.text = string.IsNullOrWhiteSpace(defaultAuthorText) ? unknownAuthorLabel : defaultAuthorText;
                }
                else authorFallbackText.text = authorOrNull;
                if (authorText != null) authorText.text = "";
                return;
            }

            if (authorText == null) return;
            if (string.IsNullOrWhiteSpace(authorOrNull))
            {
                authorText.text = string.IsNullOrWhiteSpace(defaultAuthorText) ? unknownAuthorLabel : defaultAuthorText;
            }
            else authorText.text = authorOrNull;
        }

        void UpdateTimeLabels(float elapsed, float total)
        {
            if (playTimeText != null) playTimeText.text = total <= 0f ? defaultPlayTimeText : FormatTime(elapsed);
            if (maxPlayTimeText != null) maxPlayTimeText.text = total <= 0f ? defaultMaxPlayTimeText : FormatTime(total);
        }

        string FormatTime(float seconds)
        {
            int s = Mathf.FloorToInt(seconds + 0.0001f);
            int m = s / 60;
            int r = s % 60;
            return m.ToString("00") + ":" + r.ToString("00");
        }

        void OnDestroy()
        {
            CancelPendingAudio();
            if (vmdPlayback) vmdPlayback.Clear();
            if (vmdPlaceholder) Destroy(vmdPlaceholder);
            if (overrideController) Destroy(overrideController);
            foreach (var e in entries) UnloadEntry(e);
            entries.Clear();
            byId.Clear();
        }

        IEnumerator UnloadUnusedAssetsRoutine()
        {
            yield return Resources.UnloadUnusedAssets();
        }
        void TryAutoNext()
        {
            if (autoNextScheduled) return;
            autoNextScheduled = true;
            StartCoroutine(AutoNextCo());
        }

        IEnumerator AutoNextCo()
        {
            yield return null;
            if (AtEnd(GetPlaybackTime(), 0.05f))
            {
                int target = NextIndexForAuto();
                if (target >= 0) PlayIndex(target);
            }
            autoNextScheduled = false;
        }
        public bool IsPlaying => isPlaying;
        internal bool DrivesDanceFace => isPlaying && !pendingStop && !holdDuringTransition;
        public AnimationClip GetCurrentClip() => loadedEntry != null ? loadedEntry.clip : null;
        internal float GetMotionTime()
        {
            float sample = GetPlaybackTime();
            if (!secondaryMotion || !HasAudio || !CanSeek || seekPreview.HasValue || scrubbing || !audioSource.isPlaying)
            {
                motionStamp = -1;
                return sample;
            }
            double now = Time.unscaledTimeAsDouble;
            if (motionStamp == now) return motionTime;
            float dt = (float)(now - motionStamp);
            float predicted = motionTime + dt * Speed;
            float error = sample - predicted;
            if (motionStamp < 0 || dt > .12f || Mathf.Abs(error) > .07f * Speed)
            {
                if (motionStamp >= 0) secondaryMotion.ResetPose();
                motionTime = sample;
            }
            else
            {
                float correction = error * (1f - Mathf.Exp(-8f * dt));
                float limit = .15f * dt * Speed;
                motionTime = Mathf.Clamp(predicted + Mathf.Clamp(correction, -limit, limit), 0f, currentTotalSeconds);
            }
            motionStamp = now;
            return motionTime;
        }

        public float GetPlaybackTime()
        {
            if (!isPlaying) return 0f;
            if (seekPreview.HasValue) return seekPreview.Value;
            if (HasAudio) return audioSource.timeSamples / (float)audioSource.clip.frequency;
            double elapsed = (Time.unscaledTimeAsDouble - clockStart) * Speed;
            return Mathf.Clamp(clockOffset + (float)elapsed, 0f, currentTotalSeconds);
        }
        public float GetPlaybackLength() => currentTotalSeconds;

        public void SetQueueByIndices(List<int> indices)
        {
            if (indices == null || indices.Count == 0) { filteredQueue = null; return; }
            var seen = new HashSet<int>();
            var list = new List<int>(indices.Count);
            for (int i = 0; i < indices.Count; i++)
            {
                int idx = indices[i];
                if (idx < 0 || idx >= entries.Count) continue;
                if (seen.Add(idx)) list.Add(idx);
            }
            filteredQueue = list.Count > 0 ? list : null;
        }

        public int FindIndexByTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return -1;
            for (int i = 0; i < entries.Count; i++)
                if (string.Equals(entries[i].id, title, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }

        public int ListVersion { get; private set; }

        public int ListItemCount => Mathf.Min(entries.Count, uiPool.Count);

        public Transform GetListItem(int index)
        {
            if (index < 0 || index >= ListItemCount || uiPool[index].go == null) return null;
            return uiPool[index].go.transform;
        }

        public string GetListItemTitle(int index)
        {
            if (index < 0 || index >= ListItemCount) return null;
            return entries[index].id;
        }

        bool IsModEnabled(string id)
        {
            if (SaveLoadHandler.Instance == null || SaveLoadHandler.Instance.data == null) return true;
            if (SaveLoadHandler.Instance.data.modStates.TryGetValue(id, out var on)) return on;
            return true;
        }

        IEnumerator Poll()
        {
            var wait = new WaitForSecondsRealtime(pollInterval);
            while (true)
            {
                if (!isLeader && enableSync)
                {
                    var d = Read();
                    if (d != null && d.v > lastSeenV)
                    {
                        lastSeenV = d.v;
                        if (d.cmd == "Position")
                        {
                            // A seek must never cancel an already scheduled song change.
                            bool sameSong = loadedEntry != null && (string.IsNullOrEmpty(d.sid)
                                ? loadedEntry.id == d.title : loadedEntry.stableId == d.sid);
                            if (sameSong && CanSeek && !scrubbing)
                            {
                                SetSpeed(d.speedIndex);
                                SeekTo(d.seconds + (float)Math.Max(0, UtcNow() - d.atUtc) * Speed);
                            }
                            yield return wait;
                            continue;
                        }
                        if (d.cmd != "StopPlay") SetSpeed(d.speedIndex);
                        if (scheduledCo != null) { StopCoroutine(scheduledCo); scheduledCo = null; }

                        if (d.cmd == "PlayCurrentOrFirst")
                        {
                            guardActive = true;
                            guardUntilUtc = d.atUtc;
                            EnforceHold();
                            MuteFollower();
                            ScheduleRemote(() => TryPlayCurrentOrFirst(), d.atUtc);
                        }
                        else if (d.cmd == "PlayByStableId")
                        {
                            guardActive = true;
                            guardUntilUtc = d.atUtc;
                            EnforceHold();
                            MuteFollower();
                            ScheduleRemote(() => TryPlayByStableIdOrFallback(d.sid, d.index, d.title), d.atUtc);
                        }
                        else if (d.cmd == "PlayNext")
                        {
                            guardActive = true;
                            guardUntilUtc = d.atUtc;
                            EnforceHold();
                            MuteFollower();
                            ScheduleRemote(() => PlayNext(), d.atUtc);
                        }
                        else if (d.cmd == "PlayPrev")
                        {
                            guardActive = true;
                            guardUntilUtc = d.atUtc;
                            EnforceHold();
                            MuteFollower();
                            ScheduleRemote(() => PlayPrev(), d.atUtc);
                        }
                        else if (d.cmd == "StopPlay")
                        {
                            ScheduleRemote(() => { TryStopPlay(); UnmuteFollower(); }, d.atUtc);
                        }
                    }

                }
                yield return wait;
            }
        }
        IEnumerator LeaderAutoNextWatcher()
        {
            var wait = new WaitForSecondsRealtime(0.05f);
            while (true)
            {
                if (enableSync && isLeader)
                {
                    if (CanSeek)
                    {
                        float elapsed = GetPlaybackTime();
                        if (AtEnd(elapsed, 0.18f) && !autoNextScheduled)
                        {
                            autoNextScheduled = true;
                            double at = UtcNow() + leadSeconds;
                            guardActive = true;
                            guardUntilUtc = at;
                            EnforceHold();
                            int target = NextIndexForAuto();
                            var e = target >= 0 && target < entries.Count ? entries[target] : null;
                            ScheduleLocal(() => TryPlayByStableIdOrFallback(e != null ? e.stableId : null, target, e != null ? e.id : null), at);
                            Broadcast("PlayByStableId", e != null ? e.stableId : null, target, e != null ? e.id : null, at);
                        }
                        else if (currentTotalSeconds - elapsed > 0.5f)
                        {
                            autoNextScheduled = false;
                        }
                    }
                    else
                    {
                        autoNextScheduled = false;
                    }
                }
                yield return wait;
            }
        }

        int NextFromFiltered(bool forward)
        {
            int cur = currentIndex;
            if (entries.Count == 0) return -1;

            if (filteredQueue == null || filteredQueue.Count == 0)
            {
                if (cur < 0) return 0;
                if (forward) return (cur + 1) % entries.Count;
                return cur <= 0 ? entries.Count - 1 : cur - 1;
            }
            int pos = filteredQueue.IndexOf(cur);
            if (pos < 0) return filteredQueue[0];
            if (forward) return filteredQueue[(pos + 1) % filteredQueue.Count];
            return pos == 0 ? filteredQueue[filteredQueue.Count - 1] : filteredQueue[pos - 1];
        }

        void ScheduleLocal(Action act, double atUtc)
        {
            double wait = Math.Max(0.0, atUtc - UtcNow());
            if (scheduledCo != null) StopCoroutine(scheduledCo);
            scheduledCo = StartCoroutine(Co(wait, act));
        }

        void ScheduleRemote(Action act, double atUtc)
        {
            double wait = Math.Max(0.0, atUtc - UtcNow());
            if (scheduledCo != null) StopCoroutine(scheduledCo);
            scheduledCo = StartCoroutine(Co(wait, act));
        }

        IEnumerator Co(double wait, Action act)
        {
            if (wait > 0) yield return new WaitForSecondsRealtime((float)wait);
            act();
            UnfreezeAnimator();
            guardActive = false;
            ReenableAll();
            scheduledCo = null;
        }

        void TryPlayCurrentOrFirst()
        {
            if (filteredQueue != null && filteredQueue.Count > 0)
            {
                int idx = (currentIndex >= 0 && filteredQueue.Contains(currentIndex)) ? currentIndex : filteredQueue[0];
                PlayIndex(idx);
                return;
            }
            int fallback = currentIndex < 0 ? 0 : currentIndex;
            PlayIndex(fallback);
        }

        void TryStopPlay()
        {
            StopPlay();
        }

        void TryPlayByStableIdOrFallback(string sid, int idx, string title)
        {
            if (!string.IsNullOrEmpty(sid))
            {
                if (PlayByStableId(sid)) return;
            }
            if (idx >= 0)
            {
                PlayIndex(idx);
                return;
            }
            if (!string.IsNullOrEmpty(title))
            {
                int k = FindIndexByTitle(title);
                if (k >= 0) { PlayIndex(k); return; }
            }
            TryPlayCurrentOrFirst();
        }

        void BroadcastPosition(float seconds)
        {
            if (enableSync && isLeader && loadedEntry != null)
                Broadcast("Position", loadedEntry.stableId, currentIndex, loadedEntry.id, UtcNow(), seconds);
        }

        void Broadcast(string cmd, string sid, int index, string title, double atUtc, float seconds = 0f)
        {
            var d0 = Read();
            int v = d0 != null ? d0.v + 1 : 0;
            var d = new BusCmd { v = v, cmd = cmd, sid = sid, index = index, title = title, atUtc = atUtc, writeUtc = UtcNow(), speedIndex = speedIndex, seconds = seconds };
            SafeWrite(d);
        }

        BusCmd Read()
        {
            try
            {
                if (!File.Exists(busPath)) return null;
                var s = File.ReadAllText(busPath);
                if (string.IsNullOrWhiteSpace(s)) return null;
                return JsonUtility.FromJson<BusCmd>(s);
            }
            catch { return null; }
        }

        void SafeWrite(BusCmd d)
        {
            try
            {
                string tmp = busPath + ".tmp";
                File.WriteAllText(tmp, JsonUtility.ToJson(d));
                if (File.Exists(busPath)) File.Delete(busPath);
                File.Move(tmp, busPath);
            }
            catch { }
        }

        void TryAcquireLeader()
        {
            ReleaseLeader();
            try
            {
                bool createdNew;
                leaderMutex = new Mutex(false, "MateEngine.AvatarDanceSync.Leader", out createdNew);
                isLeader = leaderMutex.WaitOne(0);
            }
            catch { isLeader = GetInstanceIndex() == 0; }
        }

        int GetInstanceIndex()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], "--instance", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out int v))
                    return Math.Max(0, v);
            return 0;
        }

        void ReleaseLeader()
        {
            if (leaderMutex != null)
            {
                try { if (isLeader) leaderMutex.ReleaseMutex(); } catch { }
                leaderMutex.Dispose();
                leaderMutex = null;
            }
            isLeader = false;
        }

        static double UtcNow()
        {
            var e = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (DateTime.UtcNow - e).TotalSeconds;
        }

        void EnforceHold()
        {
            holdDuringTransition = true;
            FreezeAnimator();
            PauseAudio();
            SetDancing(false);
            SetWaiting(true);
        }

        void FreezeAnimator()
        {
            if (animator == null) return;
            if (animatorFrozen) return;
            animatorPrevSpeed = animator.speed > 0f ? animator.speed : 1f;
            animator.speed = 0f;
            animatorFrozen = true;
        }

        void UnfreezeAnimator()
        {
            if (animator == null) return;
            animator.speed = animatorPrevSpeed > 0f ? animatorPrevSpeed : 1f;
            animatorFrozen = false;
        }

        void ReenableAll()
        {
            for (int i = 0; i < tempDisabled.Count; i++)
                if (tempDisabled[i] != null) tempDisabled[i].interactable = true;
            tempDisabled.Clear();
        }

        void MuteFollower()
        {
            if (isLeader) return;
            if (!followerMuted)
            {
                if (volumeSlider != null)
                {
                    storedSliderValue = volumeSlider.value;
                    volumeSlider.value = 0f;
                }
                if (audioSource != null)
                {
                    storedAudioVolume = audioSource.volume;
                    audioSource.volume = 0f;
                }
                followerMuted = true;
            }
        }

        public void RescanMods()
        {
            if (holdDuringTransition && playRoutine != null)
            {
                StopCoroutine(playRoutine);
                playRoutine = null;
                CancelPendingAudio();
                UnfreezeAnimator();
                holdDuringTransition = false;
                StopAndUnload();
            }
            string path = loadedEntry?.path;
            LoadAllSources();
            filteredQueue = null;
            if (loadedEntry != null)
            {
                int index = entries.FindIndex(e => string.Equals(e.path, path, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    currentIndex = index;
                    entries[index] = loadedEntry;
                    byId[loadedEntry.id] = loadedEntry;
                }
                else StopAndUnload();
            }
            if (currentIndex >= entries.Count) currentIndex = entries.Count == 0 ? -1 : 0;
            BuildListUI();
        }

        bool HasBool(string param)
        {
            if (animator == null) return false;
            var ps = animator.parameters;
            for (int i = 0; i < ps.Length; i++)
                if (ps[i].type == AnimatorControllerParameterType.Bool && ps[i].name == param)
                    return true;
            return false;
        }

        void SetWaiting(bool v)
        {
            if (HasBool(waitingParam)) animator.SetBool(waitingParam, v);
        }

        void SetDancing(bool v)
        {
            if (HasBool(customDancingParam)) animator.SetBool(customDancingParam, v);
        }

        void StopFaceDrivers()
        {
            if (vmdPlayback) vmdPlayback.Clear();
            var converter = GetComponent<AvatarDanceShapeConverter>();
            if (converter && converter.IsConverting) converter.ForceReset();
        }

        void ReleaseDanceFace()
        {
            StopFaceDrivers();
            // VMD tracks release their own bindings. Native bundle curves write
            // directly to the renderer, outside the UniversalBlendshapes layer.
            if (!animator || loadedEntry == null || !loadedEntry.clip) return;
            ResetMMDBlendShapes();
        }

        void ResetMMDBlendShapes()
        {
            if (!animator) return;
            var smrs = animator.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int s = 0; s < smrs.Length; s++)
            {
                var smr = smrs[s];
                var mesh = smr != null ? smr.sharedMesh : null;
                if (mesh == null) continue;

                int count = mesh.blendShapeCount;
                for (int i = 0; i < count; i++)
                {
                    string n = mesh.GetBlendShapeName(i);
                    if (string.IsNullOrEmpty(n)) continue;
                    if (smr.GetBlendShapeWeight(i) != 0f && VmdFace.IsExpression(VmdMotion.Name(n)))
                        smr.SetBlendShapeWeight(i, 0f);
                }
            }
        }

        // RNG, Shuffle
        public bool loopOn = false;
        public bool shuffleOn = false;

        int PickRandomFromFilteredExcludingCurrent()
        {
            if (entries.Count == 0) return -1;
            List<int> pool = (filteredQueue != null && filteredQueue.Count > 0) ? filteredQueue : Enumerable.Range(0, entries.Count).ToList();
            if (pool.Count == 0) return -1;
            if (pool.Count == 1) return pool[0];
            int pick;
            do { pick = pool[UnityEngine.Random.Range(0, pool.Count)]; } while (pick == currentIndex);
            return pick;
        }

        int NextIndexSequential(bool forward)
        {
            if (entries.Count == 0) return -1;
            if (filteredQueue == null || filteredQueue.Count == 0)
            {
                if (currentIndex < 0) return 0;
                return forward ? (currentIndex + 1) % entries.Count : (currentIndex <= 0 ? entries.Count - 1 : currentIndex - 1);
            }
            int pos = filteredQueue.IndexOf(currentIndex);
            if (pos < 0) return filteredQueue[0];
            if (forward) return filteredQueue[(pos + 1) % filteredQueue.Count];
            return pos == 0 ? filteredQueue[filteredQueue.Count - 1] : filteredQueue[pos - 1];
        }

        int NextIndexForManual(bool forward)
        {
            if (shuffleOn) return PickRandomFromFilteredExcludingCurrent();
            return NextIndexSequential(forward);
        }

        int NextIndexForAuto()
        {
            if (loopOn && currentIndex >= 0) return currentIndex;
            if (shuffleOn) return PickRandomFromFilteredExcludingCurrent();
            return NextIndexSequential(true);
        }


        void UnmuteFollower()
        {
            if (isLeader) return;
            if (followerMuted)
            {
                if (volumeSlider != null && storedSliderValue >= 0f) volumeSlider.value = storedSliderValue;
                if (audioSource != null && storedAudioVolume >= 0f) audioSource.volume = storedAudioVolume;
                followerMuted = false;
            }
        }
    }
}
