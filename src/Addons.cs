// Дополнения установщика (плагины и рендеры): AddonSet — установка и снятие, Render — выбор рендера. Окна — Pages.cs.
// Рядом с Setup.exe папка addons (собирает addons.py): addons.txt — список и состав, <Id>.7z, картинки <Id>_<n>.jpg|gif.
// Что поставлено — Archolos2_RU\addons.txt, заменённые файлы игрока — Archolos2_RU\addons\<Id>\. По ним удаляет и Uninstall.exe.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

class Addon
{
    public string Id, Name, Group, Tag, Text, Url, Rival, RivalNote, Found; // Rival — маски похожих плагинов, Found — какой из них стоит в игре
    // Url — тема плагина: авторы, обновления
    public int Mb;
    public string Md5, Main; // главный файл и его сумма: размер vdf у разных сборок бывает один
    public bool On, Installed, Foreign, Old; // Old — стоит, но не та версия, что в пакете; Foreign — такое уже лежит в игре, поставлено не нами
    public List<string> Shots = new List<string>(), Clean = new List<string>(), Preset = new List<string>(), Ini = new List<string>();
    public List<Item> Files = new List<Item>();

    public static List<Addon> Load(string dir)
    {
        var r = new List<Addon>();
        Addon a = null;
        foreach (string l in File.ReadAllLines(Path.Combine(dir, "addons.txt"), Encoding.UTF8))
        {
            if (l.StartsWith("#") || l.Trim().Length == 0) continue;
            if (l[0] == '[')
            {
                string[] p = l.Trim('[', ']').Split('|');
                r.Add(a = new Addon { Id = p[0], Name = p[1], Mb = int.Parse(p[2]), On = p[3] == "1", Group = p[4] });
                a.Shots = Directory.GetFiles(dir, a.Id + "_*.*").OrderBy(x => x).ToList();
            }
            else if (l[0] == '>') { int i = l.IndexOf('|'); a.Files.Add(new Item { Size = long.Parse(l.Substring(1, i - 1)), Path = l.Substring(i + 1) }); }
            else if (l[0] == '~') a.Clean.Add(l.Substring(1));
            else if (l[0] == '$') { int i = l.IndexOf('|'); a.Md5 = l.Substring(1, i - 1); a.Main = l.Substring(i + 1); }
            else if (l[0] == '+') a.Preset.Add(l.Substring(1));   // наш файл настроек: addons\preset\<имя>, кладём, только если своего нет; «новое место|прежнее» — плагин сам переносит оттуда
            else if (l[0] == '!') a.Ini.Add(l.Substring(1));      // «секция|ключ=значение» в Gothic.INI, только если такого ключа нет
            else if (l[0] == '?') { int i = l.IndexOf('|'); a.Rival = l.Substring(1, i - 1); a.RivalNote = l.Substring(i + 1); }
            else if (l[0] == '@') a.Url = l.Substring(1).Trim();
            else if (a.Tag == null) a.Tag = l;
            else a.Text = l;
        }
        return r;
    }
}

// Файлы дополнений в папке игры. Без окон.
class AddonSet
{
    class Got { public List<string> Files = new List<string>(), Saved = new List<string>(), Clean = new List<string>(); }

    static readonly Encoding Utf8 = new UTF8Encoding(true);
    public static string Dir { get { return Path.Combine(Engine.ExeDir, "addons"); } }
    public static bool Available { get { return File.Exists(Path.Combine(Dir, "addons.txt")); } }
    static string State(string g) { return Path.Combine(Engine.OwnDir(g), "addons.txt"); }
    static string Backup(string g, string id) { return Path.Combine(Engine.OwnDir(g), "addons", id); }

    // Строки: [Id], «=путь» — наш файл, «*путь» — наш, прежний лежит в копиях, «~маска» — что убрать после работы плагина
    static Dictionary<string, Got> Read(string g)
    {
        var r = new Dictionary<string, Got>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(State(g))) return r;
        Got a = null;
        foreach (string l in File.ReadAllLines(State(g), Utf8))
        {
            if (l.Length < 2) continue;
            string v = l.Substring(1);
            if (l[0] == '[') r[v.TrimEnd(']')] = a = new Got();
            else if (l[0] == '~') a.Clean.Add(v);
            else { a.Files.Add(v); if (l[0] == '*') a.Saved.Add(v); }
        }
        return r;
    }

    static void Write(string g, Dictionary<string, Got> s)
    {
        if (s.Count == 0) { Engine.Del(State(g)); return; }
        var l = new List<string>();
        foreach (var k in s)
        {
            l.Add("[" + k.Key + "]");
            foreach (string f in k.Value.Files) l.Add((k.Value.Saved.Contains(f) ? "*" : "=") + f);
            foreach (string c in k.Value.Clean) l.Add("~" + c);
        }
        string t = State(g) + ".new";
        File.WriteAllLines(t, l.ToArray(), Utf8);
        Engine.Del(State(g));
        File.Move(t, State(g));
    }

    public static bool Any(string g) { return File.Exists(State(g)); }

    // Что уже стоит: галочки экрана
    public static void Mark(string g, List<Addon> list)
    {
        var s = Read(g);
        bool first = s.Count == 0 && !Engine.IsInstalled(g);
        foreach (var a in list)
        {
            a.Installed = s.ContainsKey(a.Id);
            a.Foreign = !a.Installed && a.Files.Any(f => f.Path.IndexOf("\\GD3D11\\", StringComparison.OrdinalIgnoreCase) < 0 && IsKey(f.Path) && File.Exists(Path.Combine(g, f.Path)));
            a.Old = a.Installed && !Fresh(g, a);
            a.Found = Rival(g, a);
            a.On = a.Installed || (first && a.On && !a.Foreign);
        }
        if (list.Any(a => Render.Is(a) && a.Installed)) foreach (var a in list) if (Render.Is(a)) a.Foreign = false; // ddraw.dll на месте — наш, от соседнего рендера
    }

    // Похожий плагин другого автора в Data\Plugins. Только подсказать: многие наши сами уступают ему место
    static string Rival(string g, Addon a)
    {
        string d = Path.Combine(g, "Data\\Plugins");
        if (a.Rival == null || !Directory.Exists(d)) return null;
        return a.Rival.Split(',').SelectMany(m => Directory.GetFiles(d, m + ".vdf")).Select(Path.GetFileNameWithoutExtension)
            .FirstOrDefault(n => !n.Equals(a.Id, StringComparison.OrdinalIgnoreCase));
    }

    static bool Fresh(string g, Addon a)
    {
        foreach (var it in a.Files) if (Engine.Len(Path.Combine(g, it.Path)) != it.Size) return false;
        if (a.Md5 == null) return true;
        try
        {
            using (var h = System.Security.Cryptography.MD5.Create())
            using (var f = File.Open(Path.Combine(g, a.Main), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").Equals(a.Md5, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
    }

    // Названия дополнений, у которых в пакете другая версия
    public static string Updates(string g)
    {
        try
        {
            var l = Addon.Load(Dir);
            Mark(g, l);
            return string.Join(", ", l.Where(a => a.Old).Select(a => a.Name).ToArray());
        }
        catch (Exception) { return ""; } // повреждённый addons.txt назовёт кнопка «Дополнения»
    }

    // Файл, по которому видно, что дополнение уже есть: сам плагин или рендер
    static bool IsKey(string p) { return p.StartsWith("Data\\Plugins\\", StringComparison.OrdinalIgnoreCase) || p.EndsWith("\\ddraw.dll", StringComparison.OrdinalIgnoreCase); }

    // Привести папку к выбору: лишнее снять, выбранное поставить (уже стоящее — обновить)
    public static void Apply(string g, List<Addon> list, Action<int, string> progress, Func<bool> cancel)
    {
        if (!Engine.CanWrite(g)) throw new SetupError("Нет прав на запись в папку игры.");
        Engine.EnsureNotRunning(g);
        foreach (var a in list.Where(a => a.On && Render.Is(a)).Skip(1)) a.On = false; // рендер — всегда один
        var want = list.Where(a => a.On && !(a.Installed && Fresh(g, a))).ToList(); // свежее не переставляем
        Updater.FetchAddons(want, progress, cancel);
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(g));
            if (d.AvailableFreeSpace < (want.Sum(a => (long)a.Mb) + 100) << 20) throw new SetupError("Мало места на диске для плагинов.");
        }
        catch (ArgumentException) { } // сетевая папка
        foreach (var a in list) if (!a.On && Read(g).ContainsKey(a.Id)) { Remove(g, a.Id, !Render.Is(a)); if (Render.Is(a)) WipeRender(g); }
        for (int i = 0; i < want.Count; i++)
        {
            var a = want[i]; int n = i;
            if (cancel()) throw new SetupError("Установка плагинов отменена.");
            progress(100 * n / want.Count, "Плагины: " + a.Name + "...");
            try { Put(g, a, (p, s) => progress((100 * n + p) / want.Count, "Плагины: " + a.Name + "..."), cancel); }
            catch (Exception e)
            {
                Remove(g, a.Id, false);
                if (cancel()) throw new SetupError("Установка плагинов отменена.");
                throw new SetupError("Не удалось поставить «" + a.Name + "». " + e.Message);
            }
        }
    }

    static void Put(string g, Addon a, Action<int, string> progress, Func<bool> cancel)
    {
        var s = Read(g);
        Got old; s.TryGetValue(a.Id, out old);
        var now = new Got { Clean = new List<string>(a.Clean) };
        var fresh = new List<string>();
        foreach (string p in a.Preset)
        {
            string[] at = p.Split('|'); // лежит на прежнем месте — тоже «есть»: плагин перенесёт его сам
            if (!at.Any(x => File.Exists(Path.Combine(g, x)))) fresh.Add(at[0]);
            else if (old == null || !at.Any(x => old.Clean.Contains(x, StringComparer.OrdinalIgnoreCase))) continue; // файл игрока: не тронем и при снятии
            now.Clean.AddRange(at);
        }
        foreach (var it in a.Files)
        {
            string f = Path.Combine(g, it.Path);
            now.Files.Add(it.Path);
            if (old != null && old.Files.Contains(it.Path, StringComparer.OrdinalIgnoreCase))
            {
                if (old.Saved.Contains(it.Path, StringComparer.OrdinalIgnoreCase)) now.Saved.Add(it.Path);
            }
            else if (File.Exists(f))
            {
                string b = Path.Combine(Backup(g, a.Id), it.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(b));
                File.Copy(f, b, true);
                now.Saved.Add(it.Path);
            }
        }
        // Файлы прежней версии, которых в новой нет, — снять, а бывшее на их месте вернуть
        if (old != null)
            foreach (string p in old.Files.Where(p => !now.Files.Contains(p, StringComparer.OrdinalIgnoreCase)))
                Back(g, a.Id, p, old.Saved.Contains(p));
        s[a.Id] = now;
        Write(g, s); // до копирования: прерванную установку уберёт обычное снятие
        foreach (var it in a.Files)
        {
            string f = Path.Combine(g, it.Path);
            if (File.Exists(f)) File.SetAttributes(f, FileAttributes.Normal);
        }
        Engine.Extract(Path.Combine(Engine.ExeDir, "bin\\7z.exe"), Path.Combine(Dir, a.Id + ".7z"), g, progress, cancel);
        foreach (var it in a.Files)
        {
            var fi = new FileInfo(Path.Combine(g, it.Path));
            if (!fi.Exists || fi.Length != it.Size) throw new SetupError("Файл распакован не полностью: " + it.Path);
        }
        foreach (string p in fresh)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(g, p)));
            File.Copy(Path.Combine(Dir, "preset", Path.GetFileName(p)), Path.Combine(g, p), false);
        }
        if (a.Ini.Count > 0) SetIni(Path.Combine(g, "System\\Gothic.INI"), a.Ini);
    }

    // Дописать недостающие ключи. Latin1 — чтобы чужие байты файла остались как были
    static void SetIni(string f, List<string> keys)
    {
        if (!File.Exists(f)) return; // создаст игра; настройки тогда — по умолчанию плагина
        var enc = Encoding.GetEncoding(28591);
        var l = File.ReadAllText(f, enc).Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
        bool changed = false;
        foreach (string k in keys)
        {
            string sec = "[" + k.Substring(0, k.IndexOf('|')) + "]", kv = k.Substring(k.IndexOf('|') + 1), key = kv.Substring(0, kv.IndexOf('='));
            int s = l.FindIndex(x => x.Trim().Equals(sec, StringComparison.OrdinalIgnoreCase));
            if (s < 0) { l.Add(""); l.Add(sec); s = l.Count - 1; }
            int e = l.FindIndex(s + 1, x => x.TrimStart().StartsWith("["));
            if (e < 0) e = l.Count;
            if (l.GetRange(s + 1, e - s - 1).Any(x => x.Split('=')[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))) continue;
            l.Insert(s + 1, kv);
            changed = true;
        }
        if (!changed) return;
        File.SetAttributes(f, FileAttributes.Normal);
        File.WriteAllText(f + ".new", string.Join("\r\n", l.ToArray()) + "\r\n", enc);
        File.Copy(f + ".new", f, true);
        File.Delete(f + ".new");
    }

    static void Back(string g, string id, string p, bool saved)
    {
        string f = Path.Combine(g, p), b = Path.Combine(Backup(g, id), p);
        Engine.Del(f);
        if (saved && File.Exists(b)) File.Copy(b, f, true);
        // Пустые папки, кроме основных папок Готики
        for (string d = Path.GetDirectoryName(p); d.IndexOf('\\') > 0; d = Path.GetDirectoryName(d))
        {
            string x = Path.Combine(g, d);
            if (!Directory.Exists(x) || Directory.GetFileSystemEntries(x).Length > 0 || d.StartsWith("_work", StringComparison.OrdinalIgnoreCase)) break;
            Directory.Delete(x);
        }
    }

    // keepIni — сняли галочку: файлы настроек игрока остаются, вернёт дополнение — вернутся и они
    static void Remove(string g, string id, bool keepIni)
    {
        var s = Read(g); Got a;
        if (!s.TryGetValue(id, out a)) return;
        // Кэш и настройки, созданные в игре, — только если до нас этого дополнения не было
        if (a.Saved.Count == 0)
            foreach (string m in a.Clean)
            {
                string d = Path.Combine(g, Path.GetDirectoryName(m)), n = Path.GetFileName(m);
                if (!Directory.Exists(d)) continue;
                foreach (string f in Directory.GetFiles(d, n)) if (!keepIni || !f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) Engine.Del(f);
                foreach (string x in Directory.GetDirectories(d, n))
                    if ((new DirectoryInfo(x).Attributes & FileAttributes.ReparsePoint) == 0) Directory.Delete(x, true);
                if (n.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && d.EndsWith("\\ConfigPlugins", StringComparison.OrdinalIgnoreCase) && Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d); // папка настроек плагинов
            }
        foreach (string p in a.Files) Back(g, id, p, a.Saved.Contains(p));
        s.Remove(id);
        Write(g, s);
        if (Directory.Exists(Backup(g, id))) Directory.Delete(Backup(g, id), true);
        string all = Path.GetDirectoryName(Backup(g, id));
        if (Directory.Exists(all) && Directory.GetFileSystemEntries(all).Length == 0) Directory.Delete(all);
    }

    public static void RemoveAll(string g) { foreach (string id in Read(g).Keys.ToList()) Remove(g, id, false); }

    // Чем рисует GD3D11: [Display] GraphicsAPI в его UserSettings.ini. Нет файла или ключа — D3D11 (так читает и он сам)
    public static readonly string[] Apis = { "D3D11", "D3D12", "Vulkan" };
    static string GdIni(string g) { return Path.Combine(g, "System\\GD3D11\\UserSettings.ini"); }
    public static string GetApi(string g)
    {
        var b = new StringBuilder(32);
        GetPrivateProfileString("Display", "GraphicsAPI", "D3D11", b, 32, GdIni(g));
        return Apis.FirstOrDefault(x => x.Equals(b.ToString().Trim(), StringComparison.OrdinalIgnoreCase)) ?? "D3D11";
    }
    // Сменить режим. Настройки у режимов разные (после DirectX 12 в DirectX 11 темно), поэтому файл настроек — с нуля.
    // Свои значения для DirectX 12 и Vulkan GD3D11 ставит, только когда файла нет вовсе, а строка GraphicsAPI его создаёт. Поэтому пишем
    // то же, что его кнопка Reset Settings: ApplyDx12Defaults и ключи, которые без строки в файле читаются иначе (сборка 72b400033).
    // Отличия — по просьбе USER: Tone Mapping — Simple (4), а не ACES Fitted (5); автоэкспозиция выключена (0, а не 0.65)
    static readonly string[] Modern = { "General|EnableHDR|1", "General|HDRToneMap|4", "General|AutoExposureStrength|0", "General|EnableBloom|1", "General|SunLightStrength|2", "Shadows|ShadowStrength|0.15",
        "Debug|ThreadedShadowCulling|1", // на NVIDIA он выключит сам: миграция 2, пока нет SettingsVersion
        "General|ChangeToMode|2", "Shadows|PointlightShadows|2", "Display|TextureQuality|1024", "Display|WindQuality|1", "Display|WaterWaves|1", "SMAA|SharpenFactor|0.2" };
    public static void SetApi(string g, string api)
    {
        if (api == null || api == GetApi(g) || !Directory.Exists(Path.GetDirectoryName(GdIni(g)))) return;
        Engine.Del(GdIni(g));
        if (api == "D3D11") return; // файла нет — это он и есть, со своими умолчаниями
        WritePrivateProfileString("Display", "GraphicsAPI", api, GdIni(g));
        foreach (string s in Modern) { var k = s.Split('|'); WritePrivateProfileString(k[0], k[1], k[2], GdIni(g)); }
    }

    // Рендер снят: в его папке не должно остаться ничего, что подхватит другой. ZENResources — от самого мода
    static void WipeRender(string g)
    {
        string d = Path.GetDirectoryName(GdIni(g));
        if (!Directory.Exists(d) || (new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) return;
        foreach (string f in Directory.GetFiles(d)) Engine.Del(f);
        foreach (string x in Directory.GetDirectories(d))
        {
            if (Path.GetFileName(x).Equals("ZENResources", StringComparison.OrdinalIgnoreCase)) continue;
            if ((new DirectoryInfo(x).Attributes & FileAttributes.ReparsePoint) != 0) continue;
            foreach (string f in Directory.GetFiles(x, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(x, true);
        }
        if (Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d);
    }

    // Широкий экран: новая формула обзора Union. Своё значение игрока (ключ уже 1) не трогаем; нет SystemPack.ini — его создаст Union
    public static void SetFov(string g)
    {
        string f = Path.Combine(g, "System\\SystemPack.ini");
        if (!File.Exists(f)) return;
        var b = new StringBuilder(32);
        GetPrivateProfileString("PARAMETERS", "NewFOVformula", "0", b, 32, f);
        if (b.ToString().Trim() == "0") WritePrivateProfileString("PARAMETERS", "NewFOVformula", " 1", f);
    }
    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetPrivateProfileString(string sec, string key, string def, StringBuilder ret, int size, string file);
    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool WritePrivateProfileString(string sec, string key, string val, string file);
}

// Чем рисовать игру: дополнение-рендер + режим. Рендеры в addons.txt — Id на GD3D11, ставится всегда один
class Render
{
    public string Text, Note, Id, Api; // Id: null — оригинальный DirectX 7, "" — чужой рендер, не трогать
    public static bool Is(Addon a) { return a.Id.StartsWith("GD3D11"); }
    public bool Same(Render r) { return r != null && Id == r.Id && Api == r.Api; }

    public static List<Render> All(List<Addon> l)
    {
        var r = new List<Render>();
        if (l.Any(a => Is(a) && a.Foreign)) r.Add(new Render { Id = "", Text = "Свой рендер", Note = "В игре уже стоит рендер, поставленный отдельно. Оставить как есть." });
        if (l.Any(a => a.Id == "GD3D11SK")) r.Add(new Render { Id = "GD3D11SK", Text = "GD3D11 SaiyansKing SK11 - DirectX 11", Note = "Картинка проще, зато стабильнее и обычно больше FPS. Если не уверены, берите его." });
        if (l.Any(a => a.Id == "GD3D11"))
        {
            r.Add(new Render { Id = "GD3D11", Api = "D3D11", Text = "GD3D11 kirides - DirectX 11", Note = "Больше эффектов, но FPS обычно ниже, чем у SK11." });
            r.Add(new Render { Id = "GD3D11", Api = "D3D12", Text = "GD3D11 kirides - DirectX 12", Note = "Картинка красивее. На части видеокарт NVIDIA бывают вылеты." });
            r.Add(new Render { Id = "GD3D11", Api = "Vulkan", Text = "GD3D11 kirides - Vulkan", Note = "Похож на DirectX 12, но пробный: работает не на всех видеокартах." });
        }
        if (l.Any(a => a.Id == "GD3D11SK9")) r.Add(new Render { Id = "GD3D11SK9", Text = "GD3D11 SaiyansKing SK9 - DirectX 11", Note = "Для Windows 7. На Windows 10 и 11 берите SK11." });
        if (l.Any(a => a.Id == "GD3D11ALT")) r.Add(new Render { Id = "GD3D11ALT", Text = "LegacyAltRenderer - DirectX 9", Note = "Вид обычной Готики. Если видеокарта не тянет DirectX 11." });
        r.Add(new Render { Id = null, Text = "Оригинальная графика", Note = "Без рендера, как в обычной Готике 2." });
        return r;
    }

    public static Render Current(string g, List<Addon> l)
    {
        var all = All(l);
        var a = l.FirstOrDefault(x => Is(x) && x.On);
        if (a == null) return all.FirstOrDefault(r => r.Id == "") ?? all.First(r => r.Id == null);
        return all.FirstOrDefault(r => r.Id == a.Id && (r.Api == null || r.Api == AddonSet.GetApi(g))) ?? all.First(r => r.Id == a.Id);
    }

    public void Apply(List<Addon> l) { foreach (var a in l) if (Is(a)) a.On = a.Id == Id; }
}
