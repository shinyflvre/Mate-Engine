using UnityEngine;
using UnityEngine.UI;
using TMPro;
using SFB;
using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using Steamworks;
using MateEngine.Mmd;

public class MEModHandler : MonoBehaviour
{
    public Button loadModButton;
    public InputField searchInput;
    public Transform modListContainer;
    public GameObject modEntryPrefab;

    readonly List<(CanvasGroup group, LayoutElement layout, string title)> modRows = new();
    string searchQuery = "";
    ScrollRect modScroll;

    string modFolderPath;
    readonly List<ModEntry> loadedMods = new List<ModEntry>();
    static readonly Dictionary<string, GameObject> GlobalInstances = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

    void OnEnable()
    {
        if (!searchInput) return;
        modScroll = modListContainer ? modListContainer.GetComponentInParent<ScrollRect>(true) : null;
        searchInput.onValueChanged.AddListener(FilterMods);
        FilterMods(searchInput.text);
    }

    void OnDisable()
    {
        if (searchInput) searchInput.onValueChanged.RemoveListener(FilterMods);
    }

    static string SearchText(string text)
    {
        return (text ?? "").Replace("\u200B", "").Replace("\u200C", "")
            .Replace("\u200D", "").Replace("\uFEFF", "").Trim();
    }

    void FilterMods(string text)
    {
        string query = SearchText(text);
        if (string.Equals(query, searchQuery, StringComparison.OrdinalIgnoreCase)) return;
        searchQuery = query;
        foreach (var (group, layout, title) in modRows)
            if (group) ApplySearch(group, layout, title);

        if (modScroll && modScroll.isActiveAndEnabled)
        {
            modScroll.StopMovement();
            modScroll.verticalNormalizedPosition = 1f;
        }
    }

    void ApplySearch(CanvasGroup group, LayoutElement layout, string title)
    {
        bool hidden = title.IndexOf(searchQuery, StringComparison.OrdinalIgnoreCase) < 0;
        if (layout.ignoreLayout == hidden) return;
        layout.ignoreLayout = hidden;
        group.alpha = hidden ? 0f : 1f;
        group.blocksRaycasts = !hidden;
        group.interactable = !hidden;
    }

    void Start()
    {
        modFolderPath = Path.Combine(Application.persistentDataPath, "Mods");
        Directory.CreateDirectory(modFolderPath);
        if (loadModButton != null) loadModButton.onClick.AddListener(OpenFileDialogAndLoadMod);
        StartCoroutine(BootLoadMods());
    }

    System.Collections.IEnumerator BootLoadMods()
    {
        yield return null;
        LoadAllModsInFolder();
    }

    void LoadAllModsInFolder()
    {
        for (int i = modListContainer.childCount - 1; i >= 0; i--) Destroy(modListContainer.GetChild(i).gameObject);
        loadedMods.Clear();
        modRows.Clear();

        var files = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(modFolderPath, "*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(f);
                if (string.IsNullOrEmpty(ext)) continue;
                if (ext.Equals(".me", StringComparison.OrdinalIgnoreCase) || ext.Equals(".unity3d", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".vmd", StringComparison.OrdinalIgnoreCase))
                    files.Add(f);
            }
        }
        catch { }

        for (int i = 0; i < files.Count; i++)
        {
            var path = files[i];
            if (path.EndsWith(".me", StringComparison.OrdinalIgnoreCase))
                LoadME(path);
            else if (path.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase))
                LoadUnity3D(path, true, true);
        }

        foreach (var song in VmdSong.Discover(files)) AddVmd(song);
        var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
        if (dance != null) dance.RescanMods();
    }

    void AddVmd(VmdSong song)
    {
        if (loadedMods.Exists(x => string.Equals(x.localPath, song.MotionPath, StringComparison.OrdinalIgnoreCase))) return;
        string key = MmdWorkshop.DanceKey(MmdWorkshop.DanceId(song.MotionPath, modFolderPath), song.Title);
        var mod = new ModEntry { name = song.Title, localPath = song.MotionPath, type = ModType.Vmd,
            enabled = GetSavedStateOrDefault(key, true), author = "MMD", typeText = "Type: VMD" };
        loadedMods.Add(mod);
        AddToModListUI(mod, mod.enabled);
    }

    void OpenFileDialogAndLoadMod()
    {
        var ext = new[] { new ExtensionFilter("MateEngine Files", "me", "unity3d", "vmd") };
        var paths = StandaloneFileBrowser.OpenFilePanel("Select Mod or Dance Asset", ".", ext, false);
        if (paths.Length == 0 || string.IsNullOrEmpty(paths[0])) return;

        var src = paths[0];
        if (src.EndsWith(".vmd", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                AddVmd(VmdSong.Install(src, modFolderPath));
                FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>()?.RescanMods();
            }
            catch (Exception ex) { Debug.LogWarning("[VMD] Import failed: " + ex.Message); }
            return;
        }
        var dest = Path.Combine(modFolderPath, Path.GetFileName(src));
        try { File.Copy(src, dest, true); } catch { }

        if (dest.EndsWith(".me", StringComparison.OrdinalIgnoreCase))
        {
            LoadME(dest);
        }
        else if (dest.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase))
        {
            LoadUnity3D(dest, true, false);
        }

        var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
        if (dance != null) dance.RescanMods();
    }

    void LoadUnity3D(string path, bool addToUI, bool respectSavedState)
    {
        var name = Path.GetFileNameWithoutExtension(path);

        int exist = loadedMods.FindIndex(m => string.Equals(m.name, name, StringComparison.OrdinalIgnoreCase) && m.type == ModType.Unity3D);
        if (exist >= 0) loadedMods.RemoveAt(exist);

        bool enable = true;
        if (respectSavedState && SaveLoadHandler.Instance != null && SaveLoadHandler.Instance.data != null)
        {
            if (SaveLoadHandler.Instance.data.modStates.TryGetValue(name, out var s)) enable = s;
        }

        var entry = new ModEntry { name = name, localPath = path, type = ModType.Unity3D, instance = null, enabled = enable, author = "Author: Unknown", typeText = "Type: Unity3D" };

        loadedMods.Add(entry);
        if (addToUI) AddToModListUI(entry, enable);
    }

    void LoadME(string path)
    {
        string id = Path.GetFileNameWithoutExtension(path);
        string cacheRoot = Path.Combine(Application.temporaryCachePath, "ME_Cache");
        Directory.CreateDirectory(cacheRoot);
        string dst = Path.Combine(cacheRoot, id);

        bool needExtract = true;
        try
        {
            if (Directory.Exists(dst))
            {
                DateTime srcTime = File.GetLastWriteTimeUtc(path);
                DateTime dstTime = Directory.GetLastWriteTimeUtc(dst);
                if (dstTime >= srcTime) needExtract = false;
                else Directory.Delete(dst, true);
            }
            if (needExtract)
            {
                ZipFile.ExtractToDirectory(path, dst);
                Directory.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(path));
            }
        }
        catch { return; }

        string metaPath = Path.Combine(dst, "dance_meta.json");
        bool isDance = File.Exists(metaPath);

        if (isDance)
        {
            LoadMEDance(path, dst, id);
        }
        else
        {
            LoadMEObject(path, dst, id);
        }
    }

    void LoadMEDance(string mePath, string extractedDir, string id)
    {
        bool enable = GetSavedStateOrDefault(id, true);

        string bundlePath = Directory.GetFiles(extractedDir, "*.bundle", SearchOption.AllDirectories).FirstOrDefault();
        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath))
        {
            var alt = Directory.GetFiles(extractedDir, "*", SearchOption.AllDirectories).FirstOrDefault(f => Path.GetExtension(f).Equals(".bundle", StringComparison.OrdinalIgnoreCase));
            bundlePath = alt;
        }
        if (string.IsNullOrEmpty(bundlePath)) return;

        string author = "Author: Unknown";
        var metaPath = Path.Combine(extractedDir, "dance_meta.json");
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

        var entry = new ModEntry { name = id, instance = null, localPath = mePath, extractedPath = extractedDir, type = ModType.MEDance, enabled = enable, author = author, typeText = "Type: Dance" };

        loadedMods.Add(entry);
        AddToModListUI(entry, enable);
    }

    void LoadMEObject(string mePath, string extractedDir, string id)
    {
        if (GlobalInstances.TryGetValue(id, out var existing) && existing != null)
        {
            bool state = GetSavedStateOrDefault(id, existing.activeSelf);
            existing.SetActive(state);
            string a = ReadAuthorFromModInfo(extractedDir);
            string t = ReadTypeFromModType(extractedDir, "Mod");
            var entry = new ModEntry { name = id, instance = existing, localPath = mePath, extractedPath = extractedDir, type = ModType.MEObject, enabled = state, author = a, typeText = t };
            loadedMods.Add(entry);
            AddToModListUI(entry, state);
            return;
        }

        string bundlePath = null;
        try
        {
            foreach (var file in Directory.GetFiles(extractedDir, "*.bundle", SearchOption.AllDirectories))
            {
                bundlePath = file;
                break;
            }
        }
        catch { }

        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath)) return;

        AssetBundle bundle = null;
        try { bundle = AssetBundle.LoadFromFile(bundlePath); } catch { }
        if (bundle == null) return;

        GameObject prefab = null;
        try { prefab = bundle.LoadAsset<GameObject>(id); } catch { }

        if (prefab == null)
        {
            var all = bundle.LoadAllAssets<GameObject>();
            if (all != null && all.Length > 0) prefab = all[0];
        }

        GameObject instance = null;
        if (prefab != null)
        {
            try { instance = Instantiate(prefab); } catch { }
        }

        // try { bundle.Unload(false); } catch { }

        if (instance == null) return;

        var refPathJson = Path.Combine(extractedDir, "reference_paths.json");
        var sceneLinksPath = Path.Combine(extractedDir, "scene_links.json");

        var refPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sceneLinks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (File.Exists(refPathJson))
            {
                var json = File.ReadAllText(refPathJson);
                var obj = JsonUtility.FromJson<RefPathMap>(json);
                for (int i = 0; i < obj.keys.Count; i++) refPaths[obj.keys[i]] = obj.values[i];
            }
        }
        catch { }

        try
        {
            if (File.Exists(sceneLinksPath))
            {
                var json = File.ReadAllText(sceneLinksPath);
                var obj = JsonUtility.FromJson<SceneLinkMap>(json);
                for (int i = 0; i < obj.keys.Count; i++) sceneLinks[obj.keys[i]] = obj.values[i];
            }
        }
        catch { }

        ApplyReferencePaths(instance, refPaths, sceneLinks);

        bool initialState = GetSavedStateOrDefault(id, true);
        instance.SetActive(false);
        PreloadAudioClipsFromMEVoicePack(instance);
        instance.SetActive(initialState);
        instance.name = "ME_" + id;

        GlobalInstances[id] = instance;
        string a2 = ReadAuthorFromModInfo(extractedDir);
        string t2 = ReadTypeFromModType(extractedDir, "Mod");
        var entry2 = new ModEntry { name = id, instance = instance, localPath = mePath, extractedPath = extractedDir, type = ModType.MEObject, enabled = initialState, author = a2, typeText = t2, retainedBundle = bundle };
        loadedMods.Add(entry2);
        AddToModListUI(entry2, initialState);
    }

    void PreloadAudioClipsFromMEVoicePack(GameObject root)
    {
        var packs = root.GetComponentsInChildren<MEVoicePack>(true);
        for (int i = 0; i < packs.Length; i++)
        {
            var p = packs[i];
            var fields = typeof(MEVoicePack).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            for (int f = 0; f < fields.Length; f++)
            {
                var ft = fields[f].FieldType;
                var val = fields[f].GetValue(p);
                if (val == null) continue;

                if (ft == typeof(AudioClip))
                {
                    var c = (AudioClip)val;
                    if (c != null && c.loadState != AudioDataLoadState.Loaded) c.LoadAudioData();
                }
                else if (typeof(System.Collections.IEnumerable).IsAssignableFrom(ft) && ft != typeof(string))
                {
                    var en = (System.Collections.IEnumerable)val;
                    foreach (var o in en)
                    {
                        var c2 = o as AudioClip;
                        if (c2 != null && c2.loadState != AudioDataLoadState.Loaded) c2.LoadAudioData();
                    }
                }
            }
        }
    }



    void ApplyReferencePaths(GameObject root, Dictionary<string, string> refPaths, Dictionary<string, string> sceneLinks)
    {
        var allBehaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
        for (int b = 0; b < allBehaviours.Length; b++)
        {
            var mb = allBehaviours[b];
            if (mb == null) continue;
            var type = mb.GetType();
            var typeName = type.Name;

            foreach (var map in new[] { refPaths, sceneLinks })
            {
                foreach (var kv in map)
                {
                    if (!kv.Key.StartsWith(typeName + ".", StringComparison.Ordinal)) continue;

                    string rawPath = kv.Key.Substring(typeName.Length + 1);
                    GameObject sceneGO = GameObject.Find(kv.Value);
                    if (sceneGO == null) continue;

                    object current = mb;
                    Type currentType = type;

                    var parts = rawPath.Split('.');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string part = parts[i];
                        int listIndex = -1;

                        if (part.Contains("["))
                        {
                            int s = part.IndexOf('[');
                            int e = part.IndexOf(']');
                            listIndex = int.Parse(part.Substring(s + 1, e - s - 1));
                            part = part.Substring(0, s);
                        }

                        FieldInfo field = currentType.GetField(part, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (field == null) break;

                        bool isLast = (i == parts.Length - 1);

                        if (isLast)
                        {
                            if (field.FieldType == typeof(GameObject))
                                field.SetValue(current, sceneGO);
                            else if (typeof(Component).IsAssignableFrom(field.FieldType))
                            {
                                var comp = sceneGO.GetComponent(field.FieldType);
                                if (comp != null) field.SetValue(current, comp);
                            }
                        }
                        else
                        {
                            object next = field.GetValue(current);
                            if (next == null) break;

                            if (listIndex >= 0 && next is System.Collections.IList list)
                            {
                                if (listIndex >= list.Count) break;
                                current = list[listIndex];
                            }
                            else
                            {
                                current = next;
                            }

                            if (current == null) break;
                            currentType = current.GetType();
                        }
                    }
                }
            }
        }
    }

    bool GetSavedStateOrDefault(string key, bool def)
    {
        if (SaveLoadHandler.Instance == null || SaveLoadHandler.Instance.data == null) return def;
        if (SaveLoadHandler.Instance.data.modStates.TryGetValue(key, out var state)) return state;
        return def;
    }

    void AddToModListUI(ModEntry mod, bool initialState)
    {
        if (modEntryPrefab == null || modListContainer == null) return;

        var entry = Instantiate(modEntryPrefab, modListContainer);
        entry.name = "Mod_" + mod.name;

        var title = FindChildByName<TMP_Text>(entry.transform, "Title");
        if (title == null)
        {
            var legacy = FindChildByName<TextMeshProUGUI>(entry.transform, "ModNameText");
            if (legacy != null) title = legacy;
        }
        if (title != null) title.text = mod.name;

        var author = FindChildByName<TMP_Text>(entry.transform, "Author");
        if (author != null) author.text = string.IsNullOrWhiteSpace(mod.author) ? "Author: Unknown" : mod.author;

        var typeLbl = FindChildByName<TMP_Text>(entry.transform, "Type");
        if (typeLbl != null) typeLbl.text = string.IsNullOrWhiteSpace(mod.typeText) ? "Type: Unknown" : mod.typeText;


        var preview = FindChildByName<UnityEngine.UI.RawImage>(entry.transform, "RawImage");
        ulong danceId = MmdWorkshop.DanceId(mod.localPath, modFolderPath);
        LoadThumbToRawImage(preview, mod.name, danceId == 0 ? null : Path.Combine(Path.GetDirectoryName(mod.localPath), "thumb.png"));

        var tog = entry.GetComponentInChildren<Toggle>(true);
        if (tog != null)
        {
            tog.isOn = initialState;
            if (mod.type == ModType.MEObject)
            {
                if (mod.instance != null) mod.instance.SetActive(initialState);
                tog.onValueChanged.AddListener(a =>
                {
                    if (mod.instance != null) mod.instance.SetActive(a);
                    PersistState(mod.name, a);
                });
            }
            else
            {
                tog.onValueChanged.AddListener(a =>
                {
                    PersistState(MmdWorkshop.DanceKey(danceId, mod.name), a);
                    var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
                    if (dance != null) dance.RescanMods();
                });
            }
        }

        var uploadBtn = FindChildByName<Button>(entry.transform, "Upload");
        if (uploadBtn != null && danceId != 0) uploadBtn.gameObject.SetActive(false);
        else if (uploadBtn != null)
        {
            var up = uploadBtn.GetComponent<ModUploadButton>();
            var progress = FindChildByName<Slider>(entry.transform, "Progress");
            var hold = uploadBtn.GetComponent<ModUploadHoldHandler>();
            if (hold != null && hold.previewImage == null) hold.previewImage = preview;

            string existingThumb = GetThumbPath(mod.name);
            if (up != null)
            {
                up.button = uploadBtn;
                up.filePath = mod.localPath;
                up.displayName = mod.name;
                var a = mod.author.StartsWith("Author: ") ? mod.author.Substring(8) : mod.author;
                up.author = string.Equals(a, "Unknown", StringComparison.OrdinalIgnoreCase) ? null : a;
                up.isNSFW = false;
                up.thumbnailPath = File.Exists(existingThumb) ? existingThumb : null;
                up.progressBar = progress;
            }
            else
            {
                uploadBtn.onClick.AddListener(() =>
                {
                    var handler = FindFirstObjectByType<SteamWorkshopHandler>();
                    if (handler == null) return;
                    if (mod.type == ModType.Vmd)
                        handler.UploadMod(mod.localPath, mod.name, null, false,
                            File.Exists(existingThumb) ? existingThumb : null, 0UL, progress);
                    else handler.BeginUploadMod(mod.localPath, progress);
                });
            }
        }

        var removeBtn = FindChildByName<Button>(entry.transform, "Remove");
        if (removeBtn != null)
        {
            var rm = removeBtn.GetComponent<ModRemoveButton>();
            if (rm != null)
            {
                rm.button = removeBtn;
                rm.filePath = mod.localPath;
                rm.workshopId = ResolveWorkshopIdForPath(mod.localPath);
            }
            else
            {
                removeBtn.onClick.AddListener(() =>
                {
                    RemoveMod(mod, entry);
                });
            }
        }

        if (!searchInput) return;
        if (!entry.TryGetComponent(out CanvasGroup group)) group = entry.AddComponent<CanvasGroup>();
        if (!entry.TryGetComponent(out LayoutElement layout)) layout = entry.AddComponent<LayoutElement>();
        string searchTitle = SearchText(mod.name);
        modRows.Add((group, layout, searchTitle));
        ApplySearch(group, layout, searchTitle);
    }

    ulong ResolveWorkshopIdForPath(string localPath)
    {
        if (MmdWorkshop.IsVmd(localPath)) return MmdWorkshop.DanceId(localPath, modFolderPath);
        try
        {
            if (!SteamManager.Initialized) return 0UL;
            uint count = SteamUGC.GetNumSubscribedItems();
            if (count == 0) return 0UL;

            var ids = new Steamworks.PublishedFileId_t[count];
            SteamUGC.GetSubscribedItems(ids, count);

            string targetName = Path.GetFileName(localPath);
            for (int i = 0; i < ids.Length; i++)
            {
                if (!SteamUGC.GetItemInstallInfo(ids[i], out ulong _, out string installPath, 1024, out uint _)) continue;
                if (string.IsNullOrEmpty(installPath) || !Directory.Exists(installPath)) continue;
                var top = Directory.GetFiles(installPath, "*", SearchOption.TopDirectoryOnly);
                for (int f = 0; f < top.Length; f++)
                {
                    if (string.Equals(Path.GetFileName(top[f]), targetName, StringComparison.OrdinalIgnoreCase))
                        return ids[i].m_PublishedFileId;
                }
            }
        }
        catch { }
        return 0UL;
    }

    void PersistState(string name, bool a)
    {
        if (SaveLoadHandler.Instance != null && SaveLoadHandler.Instance.data != null)
        {
            SaveLoadHandler.Instance.data.modStates[name] = a;
            SaveLoadHandler.Instance.SaveToDisk();
        }
    }

    void RemoveMod(ModEntry mod, GameObject ui)
    {
        ulong danceId = MmdWorkshop.DanceId(mod.localPath, modFolderPath);
        if (danceId != 0)
        {
            SteamWorkshopHandler.Instance?.UnsubscribeDance(danceId);
            return;
        }
        if (mod.retainedBundle != null)
        {
            try { mod.retainedBundle.Unload(true); } catch { }
            mod.retainedBundle = null;
        }
        if (mod.type == ModType.MEObject)
        {

            if (mod.instance != null) Destroy(mod.instance);
            if (GlobalInstances.TryGetValue(mod.name, out var go) && go == mod.instance) GlobalInstances.Remove(mod.name);
        }


        try
        {
            if (File.Exists(mod.localPath)) File.Delete(mod.localPath);
            if (mod.type == ModType.Vmd) VmdSong.RemoveCompanions(mod.localPath);
        }
        catch (IOException ex) { Debug.LogWarning(ex.Message); }
        try { if (!string.IsNullOrEmpty(mod.extractedPath) && Directory.Exists(mod.extractedPath)) Directory.Delete(mod.extractedPath, true); } catch { }
        try
        {
            string thumb = GetThumbPath(mod.name);
            if (File.Exists(thumb)) File.Delete(thumb);
        }
        catch { }

        loadedMods.Remove(mod);
        Destroy(ui);

        var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
        if (dance != null) dance.RescanMods();

        LoadAllModsInFolder();
    }

    T FindChildByName<T>(Transform root, string name) where T : Component
    {
        if (root == null || string.IsNullOrEmpty(name)) return null;
        var trs = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < trs.Length; i++)
            if (trs[i].name == name) return trs[i].GetComponent<T>();
        return null;
    }

    Type ResolveType(string name)
    {
        var t = Type.GetType(name);
        if (t != null) return t;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            t = asm.GetType(name);
            if (t != null) return t;
        }
        return null;
    }

    [Serializable] class ModEntry { public string name; public GameObject instance; public string localPath; public string extractedPath; public ModType type; public bool enabled; public string author; public string typeText; public AssetBundle retainedBundle; }
    [Serializable] class ModInfo { public string name; public string author; public string description; public string weblink; public string buildTarget; public string timestamp; }
    [Serializable] class ModTypeInfo { public string type; }

    enum ModType { MEObject, Unity3D, MEDance, Vmd }
    [Serializable] class RefPathMap { public List<string> keys = new List<string>(); public List<string> values = new List<string>(); }
    [Serializable] class SceneLinkMap { public List<string> keys = new List<string>(); public List<string> values = new List<string>(); }

    [Serializable]
    class DanceMeta
    {
        public string songName;
        public string songAuthor;
        public string mmdAuthor;
        public float songLength;
        public string placeholderClipName;
    }

    string ReadAuthorFromModInfo(string dir)
    {
        try
        {
            var p = Path.Combine(dir, "modinfo.json");
            if (File.Exists(p))
            {
                var json = File.ReadAllText(p);
                var info = JsonUtility.FromJson<ModInfo>(json);
                if (info != null && !string.IsNullOrWhiteSpace(info.author)) return "Author: " + info.author.Trim();
            }
        }
        catch { }
        return "Author: Unknown";
    }

    string ReadTypeFromModType(string dir, string fallback)
    {
        try
        {
            var p = Path.Combine(dir, "mod_type.json");
            if (File.Exists(p))
            {
                var json = File.ReadAllText(p);
                var ti = JsonUtility.FromJson<ModTypeInfo>(json);
                if (ti != null && !string.IsNullOrWhiteSpace(ti.type)) return "Type: " + ti.type.Trim();
            }
        }
        catch { }
        return "Type: " + fallback;
    }


    string GetThumbPath(string modName)
    {
        return Path.Combine(Application.persistentDataPath, "Thumbnails", modName + "_thumb.png");
    }

    void LoadThumbToRawImage(UnityEngine.UI.RawImage img, string modName, string workshopPreview = null)
    {
        if (img == null) return;
        string p = workshopPreview ?? GetThumbPath(modName);
        if (!File.Exists(p)) return;
        var bytes = File.ReadAllBytes(p);
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        tex.LoadImage(bytes);
        img.texture = tex;
    }
}
