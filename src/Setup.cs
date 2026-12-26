// Установщик «Архолос 2.0 — русская сборка». Реестр не читает и не пишет, ярлыков не создаёт.
// Рядом: bin\7z.exe + bin\7z.dll, папки data (база, pack_data.py) и addons (дополнения, Addons.cs); чего нет — качает из релиза (Update.cs). Он же — Archolos2_RU\Uninstall.exe в папке игры.
// Сборка: build.ps1 (csc из .NET Framework 4.x, C# 5). Тест без окна:
//   Setup.exe /silent /dir:"<игра>" [/uninstall] [/addons:<Id,Id|none>] [/onlyaddons] [/api:<D3D11|D3D12|Vulkan>] [/voice:<RU|PL|RU,PL>] [/log:"<файл>"]   код 0 — успех
//   Setup.exe /silent /onlyvoice /voice:<…> /dir:"<игра>" — сменить озвучку у стоящего мода (Voice.cs)
//   Setup.exe /silent /convert /dir:"<игра>" — первую сборку переложить в новые тома, докачав только недостающее (Convert.cs)
//   Setup.exe /silent /check [/repair] /dir:"<игра>" — сверить файлы мода с суммами релиза; /repair — испорченные скачать заново, /aside — чужие тома с текстом убрать в Data\Отключено
//   Setup.exe /silent /update [/dir:"<игра>"] [/log:…] — обновления из сети (Update.cs)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Архолос 2.0 - русская сборка: установка")]
[assembly: AssemblyProduct("Архолос 2.0 - русская сборка")]
[assembly: AssemblyVersion("1.0.0.6")] // поднимать с каждым релизом: по ней установщик обновляет сам себя

class Item { public string Path, Sha; public long Size; }

class SetupError : Exception { public SetupError(string m) : base(m) { } }

// Вся работа с файлами. Без окон — чтобы проверять из командной строки.
class Engine
{
    public const string Own = "Archolos2_RU", Tmp = "convert"; // Tmp — рабочая папка патча внутри Own
    const string MarkerName = "installed.txt";
    static readonly Encoding Utf8 = new UTF8Encoding(true);

    public readonly List<Item> Items = new List<Item>(); // состав пакета
    readonly List<Item> all = new List<Item>();           // всё, что убирает удаление: пакет, база v1, конвертер, патчи
    public long Total;
    public readonly string Ver;                            // версия пакета — строка «#…» в files.txt
    public volatile bool Cancel;
    public List<string> Voice;                             // выбранная озвучка; null — какая стоит, а начисто — русская
    public List<string> Want(string g) { return Voice ?? (IsInstalled(g) ? Voices.Have(g) : Voices.Default); }

    public Engine()
    {
        Ver = Load("files.txt", Items);
        foreach (var it in Items) Total += it.Size;
        Load("extra.txt", all);
    }

    static string Load(string res, List<Item> to)
    {
        string ver = "";
        var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (st == null) return ver;
        using (var r = new StreamReader(st, Encoding.UTF8))
        {
            string l;
            while ((l = r.ReadLine()) != null)
            {
                if (l.StartsWith("#")) { ver = l.Substring(1).Trim(); continue; }
                int i = l.IndexOf('|');
                if (i < 0) continue;
                var it = new Item { Size = long.Parse(l.Substring(0, i)), Path = l.Substring(i + 1) };
                to.Add(it);
            }
        }
        return ver;
    }

    // Последняя папка — folder.txt рядом с установщиком. Нельзя записать (диск только для чтения) — просто не запомним.
    static string Memo { get { return Path.Combine(ExeDir, "folder.txt"); } }
    public static string Recall()
    {
        for (int i = 0; i < 20; i++) // до 2 с; File.Exists не спрашиваем: на занятый файл он тоже отвечает «нет»
            try
            {
                string d = File.ReadAllText(Memo, Utf8).Trim();
                return d.Length > 0 && Directory.Exists(d) ? d : "";
            }
            catch (FileNotFoundException) { break; }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        return "";
    }
    public static void Remember(string g)
    {
        try { if (g == null) Del(Memo); else File.WriteAllText(Memo, g, Utf8); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Что стоит в папке: "" — первая версия сборки (она метки версии не ставила)
    public static string Installed(string g)
    {
        string f = Path.Combine(OwnDir(g), "patch.txt");
        return File.Exists(f) ? File.ReadAllText(f, Utf8).Trim() : "";
    }

    public static string ExeDir { get { return Path.GetDirectoryName(Application.ExecutablePath); } }
    // Setup.exe запустили отдельно, чаще всего прямо из архива: распаковывать нечем
    public static string NoBin
    {
        get { return File.Exists(Path.Combine(ExeDir, "bin\\7z.exe")) ? null : "Рядом с Setup.exe нет папки bin. Распакуйте архив Archolos2_RU_Setup.zip целиком и запустите Setup.exe из распакованной папки."; }
    }
    public static string DataDir { get { return Path.Combine(ExeDir, "data"); } }

    // База рядом с установщиком: data\data.txt и все архивы из него (здесь — по размеру, суммы — при установке). null — нет или неполная
    static Manifest local; static bool localRead;
    static Manifest Local
    {
        get
        {
            if (!localRead)
            {
                localRead = true;
                try { local = Manifest.Parse(File.ReadAllText(Path.Combine(DataDir, "data.txt"), Utf8)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SetupError) { }
            }
            return local != null && local.Packs.Count > 0 && local.Packs.TrueForAll(p => Len(Path.Combine(DataDir, p.File)) == p.Size) ? local : null;
        }
    }

    // Откуда ставить базу: из папки data, нет её — из релиза. В игре уже новее, чем в data, — тоже из релиза. null — неоткуда
    public static Manifest Source(string g)
    {
        var a = Local;
        var b = Updater.News != null && Updater.News.Packs.Count > 0 ? Updater.News : null;
        if (a == null || b == null) return a ?? b;
        Version v;
        return IsInstalled(g) && Version.TryParse(Installed(g), out v) && v > a.Mod ? b : a;
    }

    // Файлы, о которых установщик не знает, не уберёт и удаление — такие не ставим
    public void Fit(Manifest m)
    {
        foreach (var p in m.Packs)
            foreach (var f in p.Files)
                if (!all.Exists(x => x.Path.Equals(f.Path, StringComparison.OrdinalIgnoreCase)))
                    throw new SetupError("Файлы мода новее установщика. Сначала обновите его: кнопка «Скачать обновления» или новый Setup.exe.");
    }

    // Хватит ли места: load — скачать в папку установщика, put — распаковать в папку игры g. null — хватит
    public static string Room(string g, long load, long put)
    {
        try
        {
            string a = Path.GetPathRoot(ExeDir), b = Path.GetPathRoot(g ?? ExeDir);
            bool one = string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            return Room(a, one ? Math.Max(load, load + put) : load, one && load > 0 && put > 0 ? string.Format(" ({0:0.0} скачать и {1:0.0} распаковать)", load / 1e9, put / 1e9) : "")
                ?? (one ? null : Room(b, put, ""));
        }
        catch (ArgumentException) { return null; } // сетевая папка — место не узнать
    }
    static string Room(string disk, long need, string why)
    {
        if (need <= 0) return null;
        long have = new DriveInfo(disk).AvailableFreeSpace;
        need += 200L << 20;
        return have >= need ? null : string.Format("Мало места на диске {0}: нужно {1:0.0} ГБ{2}, свободно {3:0.0} ГБ.", disk, need / 1e9, why, have / 1e9);
    }
    public static string OwnDir(string g) { return Path.Combine(g, Own); }
    static string BackupDir(string g) { return Path.Combine(OwnDir(g), "backup"); }
    static string Marker(string g) { return Path.Combine(OwnDir(g), MarkerName); }
    public static bool IsInstalled(string g) { return File.Exists(Marker(g)); }

    public static long Len(string f) { return File.Exists(f) ? new FileInfo(f).Length : -1; }

    // Папка игры из того, что выбрал пользователь (мог указать System)
    public static string Normalize(string p)
    {
        try
        {
            p = Path.GetFullPath(p.Trim().Trim('"')).TrimEnd('\\');
            if (p.EndsWith(":")) p += "\\";
            if (string.Equals(Path.GetFileName(p), "System", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(p, "Gothic2.exe")))
                p = Path.GetDirectoryName(p);
            return p;
        }
        catch { return p; }
    }

    // null — ставить можно; иначе причина. warn — не мешает установке.
    public string Check(string g, out string warn)
    {
        warn = null;
        if (string.IsNullOrEmpty(g) || !Directory.Exists(g)) return "Выберите папку с Готикой 2.";
        string sys = Path.Combine(g, "System");
        if (!File.Exists(Path.Combine(sys, "Gothic2.exe"))) return "В этой папке нет System\\Gothic2.exe - это не Готика 2.";
        if (!File.Exists(Path.Combine(g, "Data\\Worlds_Addon.vdf"))) return "Нет Data\\Worlds_Addon.vdf - нужна Готика 2 с дополнением «Ночь Ворона».";
        // Ванильный Shw32.dll — 124 КБ, у Union 1.0m — 4,4 МБ
        if (Len(Path.Combine(sys, "Shw32.dll")) < 1000000 || !File.Exists(Path.Combine(g, "Data\\Union.vdf")))
            return "Не найден Union. Сначала установите Union 1.0m в эту папку.";
        if (!File.Exists(Path.Combine(sys, "GothicStarter.exe"))) return "Нет System\\GothicStarter.exe - без него мод не запустить.";
        if (!IsInstalled(g) && File.Exists(Path.Combine(sys, "KmLib.dll")))
            return "Здесь уже стоит другой Архолос. Выберите чистую Готику, чтобы его не испортить.";
        var src = Source(g);
        if (src == null && !IsInstalled(g))
            return Updater.On ? "Файлов мода рядом с установщиком нет, их нужно скачать, а связи с сервером нет. Проверьте интернет и нажмите «Проверить обновления»."
                              : "Сборки в этой папке нет. Этот пакет только обновляет плагины - сначала поставьте полную сборку.";
        // Уже стоит — место спросит сама переустановка: менять дополнения можно и без него
        string no = src == null || IsInstalled(g) ? null : Space(g, src);
        if (no != null) return no;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string s32 = Path.Combine(win, Directory.Exists(Path.Combine(win, "SysWOW64")) ? "SysWOW64" : "System32");
        if (!File.Exists(Path.Combine(s32, "msvcp140.dll")) || !File.Exists(Path.Combine(s32, "vcruntime140.dll")))
            warn = "Не найден Microsoft Visual C++ 2015-2022 (x86). Без него игра не запустится - установите его с сайта Microsoft.";
        else if (!IsInstalled(g) && Directory.Exists(Path.Combine(g, "Data\\Plugins")) && Directory.GetFiles(Path.Combine(g, "Data\\Plugins"), "*.vdf").Length > 0)
            warn = "В папке есть другие плагины. С модом они не проверялись.";
        var alien = Alien.Find(g);
        if (alien.Count > 0) warn = (warn == null ? "" : warn + "\r\n\r\n") + Alien.Text(alien) + (IsInstalled(g) ? " Нажмите «Проверить файлы»: установщик предложит убрать " + (alien.Count > 1 ? "их." : "его.") : " Если это другой перевод Архолоса, уберите его из папки игры.");
        return null;
    }

    public string Space(string g, Manifest src)
    {
        var v = Want(g);
        long need = Voices.Bytes(src.Packs, v);
        // Прежние файлы сборки удаляются до распаковки — их место тоже считаем
        if (IsInstalled(g))
            foreach (var it in all)
                foreach (string f in Places(g, it.Path)) need -= Math.Max(0, Len(f));
        return Room(g, Updater.ToLoad(Voices.Packs(src, v)), need);
    }

    public static bool CanWrite(string g)
    {
        try
        {
            string f = Path.Combine(g, "System\\a2ru_test_" + Process.GetCurrentProcess().Id + ".tmp");
            File.WriteAllText(f, "");
            File.Delete(f);
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    public static void EnsureNotRunning(string g)
    {
        foreach (string n in new[] { "Gothic2.exe", "KmLib.dll", "BinkW32.dll", "GothicStarter.exe" })
        {
            string f = Path.Combine(g, "System", n);
            if (!File.Exists(f)) continue;
            try
            {
                if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
                using (File.Open(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            }
            catch (IOException) { throw new SetupError("Файл " + n + " занят. Закройте игру и GothicStarter и повторите."); }
        }
    }

    // Стартер на время игры переносит тома modvdf -> Data: файл может лежать в любом из двух мест
    public static IEnumerable<string> Places(string g, string rel)
    {
        yield return Path.Combine(g, rel);
        const string mv = "Data\\modvdf\\";
        if (rel.StartsWith(mv, StringComparison.OrdinalIgnoreCase))
            yield return Path.Combine(g, "Data", rel.Substring(mv.Length));
    }

    public static void Del(string f)
    {
        for (int i = 0; File.Exists(f); i++)
            try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); return; }
            catch (Exception e) // Uninstall.exe ещё завершается, антивирус проверяет файл: до 3 с
            {
                if (i >= 15 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                Thread.Sleep(200);
            }
    }

    static void DelEmpty(string d)
    {
        if (Directory.Exists(d) && Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d);
    }

    public void Install(string g, Action<int, string> progress)
    {
        string warn, err = Check(g, out warn);
        if (err != null) throw new SetupError(err);
        if (NoBin != null) throw new SetupError(NoBin);
        string z = Path.Combine(ExeDir, "bin\\7z.exe");
        var src = Source(g);
        if (src == null) throw new SetupError("Рядом с Setup.exe нет папки data. Скачайте или распакуйте пакет целиком.");
        Fit(src);
        if ((err = Space(g, src)) != null) throw new SetupError(err);
        if (!CanWrite(g)) throw new SetupError("Нет прав на запись в папку игры.");
        EnsureNotRunning(g);
        progress(0, "Подготовка...");
        var voice = Want(g); // до удаления прежних файлов: выбор виден по ним
        var packs = Voices.Packs(src, voice);
        // До удаления прежних файлов всё должно лежать рядом и сойтись по суммам
        var arcs = Updater.Fetch(packs, progress, () => Cancel);
        EnsureNotRunning(g); // загрузка долгая, игру могли запустить
        var pack = new List<Item>();
        long total = 1, ready = 0;
        foreach (var p in packs) { pack.AddRange(p.Files.FindAll(f => !Voices.Skip(voice, f.Path))); total += p.Bytes; }

        bool again = IsInstalled(g);
        Directory.CreateDirectory(OwnDir(g));
        // Метка ставится до копирования: прерванную установку уберёт обычное удаление
        if (!again)
        {
            var saved = new List<string>();
            foreach (var it in pack)
            {
                string f = Path.Combine(g, it.Path);
                if (!File.Exists(f)) continue;
                string b = Path.Combine(BackupDir(g), it.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(b));
                File.Copy(f, b, true);
                saved.Add(it.Path);
            }
            File.WriteAllLines(Marker(g), saved.ToArray(), Utf8);
        }
        try
        {
            foreach (var it in all)
                foreach (string f in Places(g, it.Path)) Del(f);
            for (int i = 0; i < arcs.Count; i++)
            {
                long b = packs[i].Bytes;
                Extract(z, arcs[i], g, (p, m) => progress((int)((ready + b * p / 100) * 100 / total), "Распаковка файлов..."), () => Cancel);
                ready += b;
            }
            Drop(g, voice); // пункты другой озвучки лежат в общем архиве мелочи
            foreach (var it in pack)
                if (Len(Path.Combine(g, it.Path)) != it.Size)
                    throw new SetupError("Файл распакован не полностью: " + it.Path);
            AddonSet.SetFov(g);
            PutUninstaller(g);
        }
        catch
        {
            progress(0, "Возвращаю всё как было...");
            try { Remove(g); } catch { }
            throw;
        }
        Updater.Clean();
        progress(100, "Готово.");
    }

    // Убрать файлы невыбранной озвучки; пункты стартера — раньше томов
    public void Drop(string g, ICollection<string> voice)
    {
        var l = all.FindAll(x => Voices.Skip(voice, x.Path));
        l.Sort((a, b) => string.CompareOrdinal(b.Path, a.Path));
        foreach (var it in l)
            foreach (string f in Places(g, it.Path)) Del(f);
    }

    public static void PutUninstaller(string g)
    {
        string un = Path.Combine(OwnDir(g), "Uninstall.exe");
        if (!string.Equals(Application.ExecutablePath, un, StringComparison.OrdinalIgnoreCase)) File.Copy(Application.ExecutablePath, un, true);
    }

    // Дополнения поставлены этим установщиком: снимать их должен не более старый Uninstall.exe. Базу новее пакета не трогаем
    public void AddonsDone(string g)
    {
        Version a, b;
        if (Version.TryParse(Ver, out a) && (!Version.TryParse(Installed(g), out b) || a >= b)) PutUninstaller(g);
    }

    public static void Extract(string z, string data, string g, Action<int, string> progress, Func<bool> cancel)
    {
        string to = g.EndsWith(":\\") ? "-o" + g : "-o\"" + g.TrimEnd('\\') + "\"";
        Run7z(z, "x \"" + data + "\" " + to + " -y -bso0 -bse2 -bsp1 -sccUTF-8", data, progress, cancel);
    }

    static void Run7z(string z, string args, string data, Action<int, string> progress, Func<bool> cancel)
    {
        if (NoBin != null) throw new SetupError(NoBin);
        var si = new ProcessStartInfo(z, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        var err = new StringBuilder();
        using (var p = new Process { StartInfo = si })
        {
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
            p.Start();
            p.BeginErrorReadLine();
            // Прогресс 7-Zip идёт через \b и \r без перевода строки
            var t = new Thread(() =>
            {
                var buf = new char[256]; string tail = ""; int n;
                while ((n = p.StandardOutput.Read(buf, 0, buf.Length)) > 0)
                {
                    tail += new string(buf, 0, n);
                    var m = Regex.Matches(tail, @"(\d{1,3})%");
                    if (m.Count > 0 && progress != null) progress(Math.Min(99, int.Parse(m[m.Count - 1].Groups[1].Value)), "");
                    if (tail.Length > 8) tail = tail.Substring(tail.Length - 8);
                }
            });
            t.IsBackground = true; t.Start();
            while (!p.WaitForExit(200))
                if (cancel())
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    p.WaitForExit();
                    throw new SetupError("Установка отменена.");
                }
            p.WaitForExit(); t.Join(2000);
            if (p.ExitCode != 0)
            {
                string e; lock (err) e = err.ToString().Trim();
                throw new SetupError("Не удалось распаковать " + Path.GetFileName(data) + " (код " + p.ExitCode + "). Возможно, файл скачан не полностью.\r\n" + (e.Length > 400 ? e.Substring(0, 400) : e));
            }
        }
    }

    public void Uninstall(string g)
    {
        if (!IsInstalled(g)) throw new SetupError("В этой папке сборка не установлена.");
        if (!CanWrite(g)) throw new SetupError("Нет прав на запись в папку игры.");
        EnsureNotRunning(g);
        Remove(g);
    }

    void Remove(string g)
    {
        AddonSet.RemoveAll(g);
        foreach (var it in all)
            foreach (string f in Places(g, it.Path)) Del(f);
        foreach (string rel in File.ReadAllLines(Marker(g), Utf8))
        {
            string b = Path.Combine(BackupDir(g), rel), f = Path.Combine(g, rel);
            if (rel.Length == 0 || !File.Exists(b)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.Copy(b, f, true);
        }
        string tmp = Path.Combine(OwnDir(g), Tmp); // остаток прерванного патча
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        // Пустые папки, которые могла создать установка
        DelEmpty(Path.Combine(g, "System\\GD3D11\\ZENResources"));
        DelEmpty(Path.Combine(g, "System\\GD3D11"));
        if (Directory.Exists(BackupDir(g))) Directory.Delete(BackupDir(g), true);
        Del(Path.Combine(OwnDir(g), "Uninstall.exe"));
        Del(Marker(g)); // последней: пока она есть, удаление можно повторить
        DelEmpty(OwnDir(g));
    }
}

class MainForm : Form
{
    readonly Engine eng = new Engine();
    readonly TextBox path = new TextBox();
    readonly Button browse = Ui.Plain(new Button()), go = Ui.Main(new Button()), remove = Ui.Link(new Button()), close = Ui.Plain(new Button()), more = Ui.Plain(new Button()),
        gfx = Ui.Plain(new Button()), sound = Ui.Plain(new Button()), menu = Ui.Plain(new Button()), play = Ui.Main(new Button()), renew = Ui.Link(new Button()), again = Ui.Link(new Button()), voice = Ui.Plain(new Button());
    readonly Label head = new Label(), hint = new Label(), state = new Label();
    readonly ProgressBar bar = new ProgressBar();
    readonly bool uninstallMode;
    readonly Image art;
    bool busy, done; // done — экран «Готово»
    string hintText;
    Plan plan;
    bool checking;

    public MainForm(string dir, bool uninstall)
    {
        uninstallMode = uninstall;
        SuspendLayout();
        Text = "Архолос 2.0 - русская сборка";
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.None; // масштаб — Ui.Scale
        ClientSize = new Size(Ui.W, Ui.H);
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true; BackColor = Ui.Back;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (ArgumentException) { }
        using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("back.jpg")) if (st != null) art = new Bitmap(st);

        hintText = uninstall ? "Файлы мода и плагины будут удалены, заменённые файлы - возвращены. Сохранения останутся."
                             : "";
        head.Font = new Font("Segoe UI Semibold", 16f); head.Location = new Point(596, 214); head.AutoSize = true;
        hint.SetBounds(598, 252, 490, 46);
        path.SetBounds(600, 306, 376, 26); path.ReadOnly = uninstall;
        browse.Text = "Обзор..."; browse.SetBounds(984, 303, 104, 31);
        state.SetBounds(598, 346, 490, 186);
        bar.SetBounds(600, 542, 488, 10); bar.Visible = false;
        more.Text = "Плагины"; more.SetBounds(600, 562, 94, 38);
        gfx.Text = "Графика"; gfx.SetBounds(702, 562, 94, 38);
        go.SetBounds(908, 562, 180, 38);
        // Редкие действия — строкой ссылок внизу: главное окно не должно быть стеной кнопок (USER 2026-12-26)
        again.Text = "Проверить файлы"; again.SetBounds(740, 616, 118, 34);
        voice.Text = "Озвучка"; voice.SetBounds(804, 562, 94, 38);
        menu.Text = "В меню"; menu.SetBounds(600, 562, 146, 38);
        play.Text = "Играть"; play.SetBounds(908, 562, 180, 38);
        remove.Text = "Удалить мод"; remove.SetBounds(858, 616, 87, 34);
        renew.SetBounds(590, 616, 150, 34); renew.Font = again.Font = remove.Font = new Font("Segoe UI", 9f); renew.Visible = !uninstall && Updater.On;
        sound.SetBounds(947, 616, 31, 34); sound.Visible = !uninstall && Music.Available;
        close.SetBounds(984, 616, 104, 34);
        path.Anchor = browse.Anchor = head.Anchor = hint.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        state.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
        foreach (var x in new Control[] { bar, more, gfx, again, voice, go, menu, play, remove, renew, sound, close }) x.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        foreach (var l in new[] { head, hint, state }) { l.BackColor = Color.Transparent; l.ForeColor = Ui.Ink; l.UseMnemonic = false; }
        path.BackColor = Color.FromArgb(34, 28, 28); path.ForeColor = Ui.Ink; path.BorderStyle = BorderStyle.FixedSingle;
        Controls.AddRange(new Control[] { head, hint, path, browse, state, bar, more, gfx, again, voice, go, menu, play, remove, renew, sound, close });

        browse.Click += delegate
        {
            using (var d = new FolderBrowserDialog { Description = "Папка с Готикой 2", ShowNewFolderButton = false, SelectedPath = Directory.Exists(path.Text) ? path.Text : "" })
                if (d.ShowDialog(this) == DialogResult.OK) path.Text = Engine.Normalize(d.SelectedPath);
        };
        path.TextChanged += delegate { Recheck(); };
        go.Click += delegate { Start(uninstallMode ? Job.Remove : Job.Base); };
        remove.Click += delegate { Start(Job.Remove); };
        more.Click += delegate { Start(Job.Plugins); };
        gfx.Click += delegate { Start(Job.Graphics); };
        renew.Click += delegate { if (plan != null && plan.Any) Start(Job.Update); else CheckNews(true); };
        again.Click += delegate { Start(Job.Check); };
        voice.Click += delegate { Start(Job.Voice); };
        menu.Click += delegate { Home(); };
        play.Click += delegate { Play(); };
        close.Click += delegate { Close(); };
        sound.Click += delegate { Music.Toggle(); Note(); };
        Shown += delegate { ActiveControl = First.Visible && First.Enabled ? First : close; if (sound.Visible) Music.Start(); Note(); if (renew.Visible) CheckNews(false); };
        FormClosed += delegate { Music.Stop(); };
        FormClosing += (s, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            if (!uninstallMode && MessageBox.Show(this, "Прервать установку?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                eng.Cancel = true;
        };
        path.Text = dir ?? "";
        Home();
        Ui.Scale(this);
    }

    enum Job { Base, Plugins, Graphics, Remove, Update, Convert, Voice, Check, Repair }

    void Note() { sound.Text = Music.On ? "\u266B" : "\u2715"; }

    // Картинка заполняет окно без искажения
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (art == null) { base.OnPaintBackground(e); return; }
        float k = Math.Max((float)ClientSize.Width / art.Width, (float)ClientSize.Height / art.Height), w = art.Width * k, h = art.Height * k;
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
        e.Graphics.DrawImage(art, new RectangleF((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h));
    }

    void Say(string s, Color c) { state.Text = s; state.ForeColor = c; }

    // Главная страница
    void Home()
    {
        done = false;
        head.Text = uninstallMode ? "Удаление мода" : "Установка мода"; head.ForeColor = Ui.Ink; hint.Text = hintText;
        go.Text = uninstallMode ? "Удалить" : "Установить"; close.Text = "Выход"; close.Enabled = true;
        path.Visible = browse.Visible = go.Visible = path.Enabled = remove.Enabled = true; browse.Enabled = !uninstallMode;
        menu.Visible = play.Visible = again.Visible = bar.Visible = false; bar.Value = 0;
        renew.Visible = !uninstallMode && Updater.On;
        AcceptButton = go;
        Recheck();
    }

    // Главная (красная) кнопка: ставить или обновлять есть что — go, мод уже свежий — «Играть»
    Button First { get { return go.Visible ? go : play.Visible ? play : more; } }

    void Recheck()
    {
        if (busy || done) return;
        string g = Engine.Normalize(path.Text), warn = null;
        bool inst = Engine.IsInstalled(g);
        remove.Visible = inst && !uninstallMode;
        more.Visible = gfx.Visible = inst && !uninstallMode && AddonSet.Available;
        voice.Visible = inst && !uninstallMode && Updater.Find(g, "Data\\modvdf\\A2_Main.mod") != null;
        if (uninstallMode)
        {
            go.Enabled = inst;
            Say(inst ? "" : "В этой папке сборка не установлена.", Ui.Bad);
            return;
        }
        string err = eng.Check(g, out warn);
        if (Engine.NoBin != null) err = Engine.NoBin;
        go.Enabled = err == null;
        string have = inst ? Engine.Installed(g) : null;
        var src = Engine.Source(g);
        var v = inst ? Voices.Have(g) : Voices.Default;
        long load = src == null || inst ? 0 : Updater.ToLoad(Voices.Packs(src, v)), size = src == null ? eng.Total : Voices.Bytes(src.Packs, v);
        hint.Text = string.Format("Нужна папка с Готикой 2 «Ночь Ворона» и Union. Мод займёт {0:0.0} ГБ{1}. Реестр Windows не меняется.", size / 1e9, load > 0 ? string.Format(", скачать нужно {0:0.0} ГБ", load / 1e9) : "");
        if (inst) hint.Text = (have == "" ? "Первая сборка." : "Сборка " + have + ".") + " Озвучка: " + (v.Count > 1 ? "русская и польская." : v[0] == "RU" ? "русская." : "польская.") + " Сохранения при любых изменениях остаются.";
        plan = Updater.News == null || Engine.NoBin != null ? null : new Plan(Updater.News, g);
        Version x, y;
        bool same = src != null && have == src.Mod.ToString(), newer = src != null && Version.TryParse(have, out x) && Version.TryParse(src.Mod.ToString(), out y) && x > y;
        bool part = PartOnly(src);
        head.Text = inst ? "Архолос 2.0 уже установлен" : src != null || Updater.On ? "Установка мода" : "Плагины Архолоса 2.0";
        again.Visible = inst && same;
        go.Visible = !(inst && (same || newer)) && (src != null || !inst && Updater.On);
        play.Visible = inst && !go.Visible && err == null;
        play.Enabled = true; again.Enabled = err == null;
        AcceptButton = First;
        string upd = more.Visible && err == null ? AddonSet.Updates(g) : "";
        go.Text = inst ? "Обновить мод" : AddonSet.Available ? "Далее" : "Установить";
        more.Enabled = gfx.Enabled = voice.Enabled = err == null;
        if (src == null && !inst && checking) Say("Узнаю, что нужно скачать...", Ui.Ink);
        else if (err != null) Say(err, Ui.Bad);
        else if (warn != null) Say(warn, Ui.Warn);
        else if (upd != "" && (same || src == null)) Say("Можно обновить: " + upd + ". Откройте «Плагины» или «Графика» и нажмите «Применить».", Ui.Good);
        else if (src == null && !more.Visible) Say("Мод установлен, сборка " + have + ". Можно играть.", Ui.Good);
        else if (src == null) Say("Мод установлен. Можно играть.", Ui.Good);
        else if (!inst) Say("Папка подходит, можно устанавливать.", Ui.Good);
        else if (same) Say(plan != null && !plan.Any ? "Мод установлен, версия свежая. Можно играть." : "Мод установлен. Можно играть.", Ui.Good);
        else if (Converter.Offer(g, src)) Say(string.Format("Здесь стоит наша первая сборка, вышла {0}. Мод не придётся качать заново: почти всё нужное уже есть на диске. Скачать {1} МБ. Нажмите «Обновить мод».", src.Mod, Math.Max(1, Converter.ToLoad(src, v) >> 20)), Ui.Good);
        else if (part) Say("Здесь стоит сборка " + have + ".", Ui.Good);
        else if (newer) Say("Здесь стоит сборка " + have + ", она новее, чем в папке data. Можно играть.", Ui.Good);
        else Say("Здесь стоит " + (have == "" ? "наша первая сборка" : "сборка " + have) + (src == Updater.News ? ", вышла " : ", в пакете - ") + src.Mod + ". «Обновить мод» заменит файлы мода. Сохранения, плагины и настройки останутся.", Ui.Good);
        renew.Enabled = !checking && Engine.NoBin == null;
        bool fresh = plan != null && plan.Any;
        renew.Text = fresh ? "Скачать обновления" : "Проверить обновления";
        if (fresh) Ui.Main(renew); else Ui.Link(renew);
        if (plan != null && plan.Text != "") Say((state.Text + "\r\n\r\n" + plan.Text).Trim(), state.ForeColor);
    }

    // Базы рядом нет, а в игре прежняя сборка: качать только изменившееся, а не весь мод заново
    bool PartOnly(Manifest src) { return plan != null && plan.Mod && src == Updater.News; }

    // Список обновлений — в фоне. ask — нажата кнопка: говорим и «нет обновлений», и об ошибке; при запуске молчим
    void CheckNews(bool ask)
    {
        checking = true; renew.Enabled = false;
        if (ask) Say("Проверяю обновления...", Ui.Ink); else Recheck();
        var th = new Thread(() =>
        {
            string err = null;
            try { Updater.Refresh(ask ? 15000 : 5000); }
            catch (SetupError e) { err = e.Message; }
            catch (Exception e) { err = "Ошибка: " + e.Message; }
            try
            {
                BeginInvoke((Action)(() =>
                {
                    checking = false; renew.Enabled = !busy && Engine.NoBin == null;
                    if (busy || done || Controls[0] is Page) return;
                    Recheck();
                    if (ask && err != null) Say(err, Ui.Bad);
                    else if (ask && plan != null && plan.Text == "") Say("Обновлений нет, всё свежее.", Ui.Good);
                }));
            }
            catch (InvalidOperationException) { } // окно уже закрыли
        });
        th.IsBackground = true; th.Start();
    }

    void Open(Page p, Action ok, Action back)
    {
        var under = new List<Control>();
        foreach (Control x in Controls) if (x.Visible) under.Add(x);
        p.Closing2 = yes =>
        {
            foreach (var x in under) x.Visible = true;
            Controls.Remove(p); p.Dispose();
            AcceptButton = First; CancelButton = null;
            if (yes) ok(); else if (back != null) back();
        };
        p.Dock = DockStyle.Fill;
        Controls.Add(p); p.BringToFront(); p.Show();
        foreach (var x in under) x.Visible = false;
        AcceptButton = p.Ok; CancelButton = p.Cancel;
        p.Ok.Focus();
    }

    void Start(Job job)
    {
        string g = Engine.Normalize(path.Text);
        eng.Voice = null;
        if ((job != Job.Update || Engine.IsInstalled(g)) && !Engine.CanWrite(g))
        {
            if (MessageBox.Show(this, "Для этой папки нужны права администратора. Перезапустить установщик с ними?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "/dir:\"" + g + "\"" + (job == Job.Remove ? " /uninstall" : "")) { UseShellExecute = true, Verb = "runas" });
                Close();
            }
            catch (System.ComponentModel.Win32Exception) { } // отказ в окне UAC
            return;
        }
        if (job == Job.Remove)
        {
            if (uninstallMode || MessageBox.Show(this, "Удалить мод из этой папки? Сохранения останутся.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Run(g, job, null, null);
            return;
        }
        var src = Engine.Source(g);
        if (job == Job.Base && PartOnly(src)) job = Job.Update;
        if (job == Job.Update) { Run(g, job, null, null); return; }
        if (job == Job.Base && Converter.Offer(g, src))
        {
            FirstBuild(g, src, true, List(g));
            return;
        }
        var add = List(g);
        if (broken) return;
        bool was = Engine.IsInstalled(g);
        if (job == Job.Graphics)
        {
            var p = new GraphicsPage(add, Render.Current(g, add), true);
            Open(p, () => { p.Choice.Apply(add); Run(g, job, add, p.Choice.Api); }, null);
        }
        else if (job == Job.Plugins) Open(new AddonsPage(add, true), () => Run(g, job, add, null), null);
        else if (job == Job.Check) Run(g, job, add, null);
        else if (job == Job.Voice) PickVoice(g, src, job, "Применить", () => Run(g, job, null, null), null);
        else if (!was) Wizard(g, src, add, add == null ? null : Render.Current(g, add));
        // Первая сборка, а весь мод лежит рядом: качать нечего, но озвучку выбрать можно
        else if (Converter.Fits(g)) PickVoice(g, src, job, "Обновить", () => Run(g, job, add, null), null);
        // При переустановке базы выбор прежний
        else
            Run(g, job, add, null);
    }

    // Список дополнений с отметками, что стоит в игре. broken — файл списка испорчен, сказано в окне
    bool broken;
    List<Addon> List(string g)
    {
        broken = false;
        if (!AddonSet.Available) return null;
        try
        {
            var l = Addon.Load(AddonSet.Dir);
            AddonSet.Mark(g, l);
            return l;
        }
        catch (Exception) { broken = true; Say("Повреждён файл addons\\addons.txt. Скачайте или распакуйте пакет целиком.", Ui.Bad); return null; }
    }

    // Первая установка: озвучка -> графика -> дополнения -> установка
    void Wizard(string g, Manifest src, List<Addon> add, Render r)
    {
        PickVoice(g, src, Job.Base, add == null ? "Установить" : "Далее", () => { if (add == null) Run(g, Job.Base, null, null); else Looks(g, src, add, r); }, null);
    }
    void Looks(string g, Manifest src, List<Addon> add, Render r)
    {
        var p = new GraphicsPage(add, r, false);
        Open(p, () => { p.Choice.Apply(add); Open(new AddonsPage(add, false), () => Run(g, Job.Base, add, p.Choice.Api), () => Looks(g, src, add, p.Choice)); }, () => Wizard(g, src, add, r));
    }

    // Стоит первая сборка: что делать с её файлами -> озвучка -> работа
    void FirstBuild(string g, Manifest src, bool keep, List<Addon> add)
    {
        if (broken) return;
        var p = new FirstPage(Converter.ToLoad(src, Voices.Default), Updater.ToLoad(Voices.Packs(src, Voices.Default)), keep);
        Open(p, () =>
        {
            var job = p.Keep ? Job.Convert : Job.Base;
            PickVoice(g, src, job, "Обновить", () => Run(g, job, add, null), () => FirstBuild(g, src, p.Keep, add));
        }, null);
    }

    void PickVoice(string g, Manifest src, Job job, string ok, Action next, Action prev)
    {
        var have = Voices.Have(g);
        // Начальные галочки: что стоит, а при возврате на страницу — что уже выбрали
        var p = new VoicePage(eng.Want(g), job == Job.Voice ? have : null, ok, v => Cost(g, src, job, v));
        Open(p, () => { eng.Voice = p.Choice; next(); }, prev);
    }

    // Итог под галочками: { сколько качать и места, почему нельзя или null }
    string[] Cost(string g, Manifest src, Job job, List<string> v)
    {
        long load; string no, s;
        if (job == Job.Voice)
        {
            no = Voices.Check(g, src, v, out load);
            return new[] { load > 0 ? "Скачать: " + Gb(load) + "." : "", no };
        }
        if (v.Count == 0) return new[] { "", "Нужна хотя бы одна озвучка." };
        if (job == Job.Convert) { load = Converter.ToLoad(src, v); no = Converter.Space(g, src, v); s = Gb(Converter.Size(src, v)); }
        else
        {
            var was = eng.Voice;
            eng.Voice = v;
            try { no = eng.Space(g, src); } finally { eng.Voice = was; }
            load = Updater.ToLoad(Voices.Packs(src, v)); s = Gb(Voices.Bytes(src.Packs, v));
        }
        return new[] { (load > 0 ? "Скачать: " + Gb(load) + ". " : "") + "Мод займёт на диске " + s + ".", no };
    }
    public static string Gb(long n) { return n < 1000000000 ? Math.Max(1, n >> 20) + " МБ" : string.Format("{0:0.0} ГБ", n / 1e9); }

    void Run(string g, Job job, List<Addon> add, string api)
    {
        busy = true; eng.Cancel = false;
        path.Enabled = browse.Enabled = go.Enabled = remove.Enabled = more.Enabled = gfx.Enabled = voice.Enabled = renew.Enabled = play.Enabled = again.Enabled = false; bar.Visible = true;
        close.Text = job == Job.Remove ? "Выход" : "Отмена"; close.Enabled = job != Job.Remove;
        Say(job == Job.Remove ? "Удаление..." : "Подготовка...", Ui.Ink);
        var th = new Thread(() =>
        {
            string err = null;
            bool baseDone = false, restart = false;
            Action<int, string> show = (p, s) => BeginInvoke((Action)(() => { bar.Value = p; Say(s + (p > 0 && p < 100 ? " " + p + "%" : ""), Ui.Ink); }));
            try
            {
                if (job == Job.Remove) eng.Uninstall(g);
                else if (job == Job.Update) restart = Updater.Apply(plan, eng, g, show, () => eng.Cancel);
                else
                {
                    if (add != null) Updater.FetchAddons(add.FindAll(x => x.On && (!x.Installed || x.Old)), show, () => eng.Cancel); // раньше мода: не скачалось — ничего не тронуто
                    if (job == Job.Base) eng.Install(g, show);
                    if (job == Job.Convert) Converter.Run(eng, g, Engine.Source(g), show);
                    if (job == Job.Check)
                    {
                        int n;
                        bad = Updater.Check(g, Engine.Source(g), show, () => eng.Cancel, out n);
                        BeginInvoke((Action)(() => Checked(g, n, add)));
                        return;
                    }
                    if (job == Job.Repair) Updater.Repair(eng, g, Engine.Source(g), bad, show, () => eng.Cancel);
                    if (job == Job.Voice) Voices.Apply(eng, g, Engine.Source(g), eng.Want(g), show);
                    baseDone = job == Job.Base || job == Job.Convert;
                    if (add != null) AddonSet.Apply(g, add, show, () => eng.Cancel);
                    AddonSet.SetApi(g, api);
                    if (!baseDone) eng.AddonsDone(g);
                }
            }
            catch (SetupError e) { err = e.Message; }
            catch (Exception e) { err = "Ошибка: " + e.Message; }
            if (err != null && baseDone) err = "Мод установлен, но без части плагинов. " + err;
            BeginInvoke((Action)(() =>
            {
                if (!restart) { Done(g, job, err); return; }
                busy = false;
                try { Updater.Restart(g); Close(); }
                catch (System.ComponentModel.Win32Exception) { Home(); Say("Установщик обновлён. Закройте его и запустите снова.", Ui.Good); }
            }));
        });
        th.IsBackground = true;
        th.Start();
    }

    List<Item> bad = new List<Item>(); // что нашла последняя проверка

    // Проверка закончена: всё цело или спросить, исправлять ли. Плагины чинит обычная установка: не та сумма — поставит заново
    void Checked(string g, int count, List<Addon> add)
    {
        busy = false;
        var alien = Alien.Find(g);
        if (alien.Count > 0 && MessageBox.Show(this, Alien.Text(alien) + "\r\n\r\nОбычно это другой перевод Архолоса. Вместе с нашим он может ломать игру, особенно после обновления мода.\r\n\r\nПеренести в папку Data\\Отключено? Ничего не удалится, вернуть можно в любой момент.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            try { Alien.Move(g, alien); alien.Clear(); }
            catch (Exception e) { Home(); Say("Не удалось перенести файл: " + e.Message, Ui.Bad); return; }
        Home();
        var plug = add == null ? new List<Addon>() : add.FindAll(x => x.Old);
        if (bad.Count + plug.Count == 0) { if (alien.Count == 0) Say("Проверено файлов мода: " + count + ". Все на месте и целы, плагины тоже.", Ui.Good); return; }
        var l = bad.ConvertAll(f => Path.GetFileName(f.Path));
        l.AddRange(plug.ConvertAll(x => x.Name + " (плагин)"));
        string names = string.Join(", ", l.GetRange(0, Math.Min(8, l.Count)).ToArray()) + (l.Count > 8 ? " и ещё " + (l.Count - 8) : "");
        long load = Updater.ToRepair(Engine.Source(g), bad);
        Say("Повреждены или потеряны: " + names + ".", Ui.Warn);
        if (MessageBox.Show(this, "Повреждены или потеряны:\r\n\r\n" + names + "\r\n\r\nИсправить? " + (load > 0 ? "Скачать нужно " + Gb(load) + ". " : "") + "Сохранения и настройки останутся.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            Run(g, Job.Repair, add, null);
    }

    void Done(string g, Job job, string err)
    {
        busy = false;
        if (err != null) { Home(); Say(err, Ui.Bad); return; }
        if (job == Job.Repair) { Updater.Clean(); Home(); Say("Исправлено, теперь все файлы на месте. Можно играть.", Ui.Good); return; }
        if (job == Job.Update) { Home(); Say(("Обновления установлены.\r\n\r\n" + state.Text).Trim(), Ui.Good); return; }
        // Экран «Готово»: полсекунды без кнопок, чтобы второй щелчок по «Установить» ничего не запустил
        done = true;
        Engine.Remember(job == Job.Remove ? null : g);
        head.Text = job == Job.Remove ? "Мод удалён" : job == Job.Plugins ? "Плагины готовы" : job == Job.Graphics ? "Графика изменена" : job == Job.Voice ? "Озвучка готова" : "Мод установлен";
        head.ForeColor = Ui.Good;
        hint.Text = job == Job.Remove ? "Сохранения остались в папке игры." : "Папка: " + g;
        path.Visible = browse.Visible = go.Visible = remove.Visible = more.Visible = gfx.Visible = voice.Visible = renew.Visible = again.Visible = bar.Visible = false;
        Say(job == Job.Remove ? "" : "В окне запуска выберите один из пунктов «Архолос 2.0». Позже игру запускает System\\GothicStarter.exe."
              + (job == Job.Base || job == Job.Convert ? "\r\n\r\nПервый запуск дольше обычного: до меню может пройти минута-две, первая загрузка мира тоже небыстрая. Игра не зависла, потом будет быстрее." : "")
              + (job == Job.Graphics ? "\r\n\r\nПервый запуск после смены графики тоже дольше: рендер готовит шейдеры." : ""), Ui.Ink);
        menu.Visible = !uninstallMode; play.Visible = job != Job.Remove;
        close.Text = "Выход"; menu.Enabled = play.Enabled = close.Enabled = false;
        AcceptButton = null;
        var t = new System.Windows.Forms.Timer { Interval = 700 };
        t.Tick += delegate { t.Stop(); t.Dispose(); menu.Enabled = play.Enabled = close.Enabled = true; (play.Visible ? play : close).Focus(); };
        t.Start();
        Activate();
    }

    void Play()
    {
        string sys = Path.Combine(Engine.Normalize(path.Text), "System");
        try { Process.Start(new ProcessStartInfo(Path.Combine(sys, "GothicStarter.exe")) { WorkingDirectory = sys, UseShellExecute = true }); Close(); }
        catch (System.ComponentModel.Win32Exception e) { Say("Не удалось запустить игру: " + e.Message, Ui.Bad); }
    }
}

// Музыка главного меню мода: bin\\menu.mp3 через MCI. Нет файла или звука — просто тихо
static class Music
{
    static string File { get { return Path.Combine(Engine.ExeDir, "bin\\menu.mp3"); } }
    static string Flag { get { return Path.Combine(Engine.ExeDir, "nomusic.txt"); } }
    public static bool Available { get { return System.IO.File.Exists(File); } }
    public static bool On { get; private set; }

    [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int mciSendString(string cmd, StringBuilder ret, int size, IntPtr cb);
    static bool Do(string c) { return mciSendString(c, null, 0, IntPtr.Zero) == 0; }

    public static void Start()
    {
        if (!System.IO.File.Exists(Flag)) Play();
    }
    static void Play()
    {
        On = Do("open \"" + File + "\" type mpegvideo alias a2") && Do("setaudio a2 volume to 350") && Do("play a2 repeat");
    }
    public static void Stop() { Do("close a2"); On = false; }
    public static void Toggle()
    {
        if (On) Stop(); else Play();
        try { if (On) Engine.Del(Flag); else System.IO.File.WriteAllText(Flag, ""); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

static class Program
{
    public static string Arg(string[] a, string k)
    {
        foreach (string s in a) if (s.StartsWith(k, StringComparison.OrdinalIgnoreCase)) return s.Substring(k.Length).Trim('"');
        return null;
    }

    [STAThread]
    public static int Main(string[] a)
    {
        string dir = Arg(a, "/dir:"), log = Arg(a, "/log:");
        bool un = Arg(a, "/uninstall") != null, silent = Arg(a, "/silent") != null;

        // Archolos2_RU\Uninstall.exe не может удалить сам себя: работает копия из временной папки
        string own = Engine.ExeDir;
        if (string.Equals(Path.GetFileName(own), Engine.Own, StringComparison.OrdinalIgnoreCase) && Engine.IsInstalled(Path.GetDirectoryName(own)))
        {
            string tmp = Path.Combine(Path.GetTempPath(), "Archolos2_RU_Uninstall.exe");
            File.Copy(Application.ExecutablePath, tmp, true);
            var p = Process.Start(new ProcessStartInfo(tmp, "/uninstall /dir:\"" + Path.GetDirectoryName(own) + "\"" + (silent ? " /silent" : "") + (log != null ? " /log:\"" + log + "\"" : "")) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            return p == null ? 1 : 0;
        }
        Updater.Init(a, Arg(a, "/from:"));
        if (silent)
        {
            string res = "OK";
            try
            {
                var e = new Engine();
                string g = Engine.Normalize(dir ?? "");
                string want = Arg(a, "/addons:");
                bool update = Arg(a, "/update") != null, only = Arg(a, "/onlyaddons") != null, conv = Arg(a, "/convert") != null, onlyVoice = Arg(a, "/onlyvoice") != null;
                string voice = Arg(a, "/voice:"); bool check = Arg(a, "/check") != null;
                if (voice != null) e.Voice = Voices.Parse(voice); else if (onlyVoice) throw new SetupError("Не указано, какая озвучка: /voice:RU,PL.");
                if (update && !Updater.On) throw new SetupError("Адрес обновлений не задан.");
                if (Updater.On && !un && (update || Engine.Source(g) == null || !AddonSet.Available))
                    try { Updater.Refresh(15000); } catch (SetupError) { if (update || !only && Engine.Source(g) == null) throw; }
                if (un) e.Uninstall(g);
                else if (update)
                {
                    if (Updater.Apply(new Plan(Updater.News, g), e, g, (x, s) => { }, () => false)) { Updater.Restart(g); return 0; }
                }
                else if (check)
                {
                    int n;
                    var m = Engine.Source(g);
                    var bad = Updater.Check(g, m, (x, s) => { }, () => false, out n);
                    if (Arg(a, "/repair") != null) Updater.Repair(e, g, m, bad, (x, s) => { }, () => false);
                    else if (bad.Count > 0) throw new SetupError("Повреждены или потеряны: " + string.Join(", ", bad.ConvertAll(f => f.Path).ToArray()));
                    Updater.Clean();
                    var alien = Alien.Find(g);
                    if (alien.Count > 0 && Arg(a, "/aside") != null) Alien.Move(g, alien);
                    else if (alien.Count > 0) throw new SetupError(Alien.Text(alien));
                }
                else if (onlyVoice) { Voices.Apply(e, g, Engine.Source(g), e.Voice, (x, s) => { }); e.AddonsDone(g); }
                else
                {
                    var add = AddonSet.Available ? Addon.Load(AddonSet.Dir) : null;
                    if (add != null) AddonSet.Mark(g, add);
                    if (add != null && want != null)
                        foreach (var x in add) x.On = Array.IndexOf(want.Split(','), x.Id) >= 0;
                    if (add != null) Updater.FetchAddons(add.FindAll(x => x.On && (!x.Installed || x.Old)), (x, s) => { }, () => false);
                    if (conv) Converter.Run(e, g, Engine.Source(g), (x, s) => { });
                    else if (!only) e.Install(g, (x, s) => { });
                    else if (!Engine.IsInstalled(g)) throw new SetupError("В этой папке сборка не установлена.");
                    if (add != null) AddonSet.Apply(g, add, (x, s) => { }, () => false);
                    AddonSet.SetApi(g, Arg(a, "/api:"));
                    if (only) e.AddonsDone(g);
                }
            }
            catch (Exception ex) { res = ex.Message; }
            if (log != null) File.WriteAllText(log, res, Encoding.UTF8);
            return res == "OK" ? 0 : 1;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(dir ?? Engine.Recall(), un));
        return 0;
    }
}
