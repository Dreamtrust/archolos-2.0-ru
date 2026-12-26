// Перекладка первой сборки (A2RU_*) в тома новой раскладки прямо у игрока, чтобы не качать мод заново. Проверка — test_convert.py.
// convert\convert.txt и рецепты r_*.gz (заголовок и каталог тома) заморожены: они подходят только к выложенной первой сборке.
//   same — старый том под новым именем; make — собрать из старых по именам файлов; остальное (Main, dll, ini) — архивы релиза.
// Русские голоса первой сборки — ADPCM, в новой — Ogg, побайтно такой набор не получить: остаётся прежний, три тома вместо двух.
// Польских голосов в первой сборке не было: выбраны — качаются из релиза, озвучку выбирает игрок (Voice.cs). Признак такого набора — A2_VoiceRU3.mod, его учитывает и Update.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

class Vol
{
    public string Name, Sha, Kind;   // main — внутри exe патча; same — старый том под новым именем; make — собрать по рецепту
    public long Size;
    public string File { get { return "A2_" + Name + ".mod"; } }
}

// Тома VDF: заголовок 296 байт + записи по 80
static class Vdf
{
    public class Src { public FileStream F; public long Off, Size; }
    class Entry { public string Path; public long Off, Size; }

    // Байт в байт: имена и ini в cp1251
    public static readonly Encoding Raw = Encoding.GetEncoding(28591);

    public static byte[] Res(string n)
    {
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(n))
        using (var m = new MemoryStream())
        {
            if (s == null) return null;
            if (n.EndsWith(".gz")) using (var z = new GZipStream(s, CompressionMode.Decompress)) z.CopyTo(m);
            else s.CopyTo(m);
            return m.ToArray();
        }
    }

    static List<Entry> Parse(byte[] head)
    {
        var r = new List<Entry>();
        Walk(head, BitConverter.ToInt32(head, 288), 0, "", r);
        return r;
    }

    static void Walk(byte[] h, int root, int i, string prefix, List<Entry> r)
    {
        while (true)
        {
            int p = root + i * 80;
            string n = Raw.GetString(h, p, 64);
            int z = n.IndexOf('\0');
            n = prefix + (z >= 0 ? n.Substring(0, z) : n).TrimEnd().ToUpperInvariant();
            uint off = BitConverter.ToUInt32(h, p + 64), size = BitConverter.ToUInt32(h, p + 68), type = BitConverter.ToUInt32(h, p + 72);
            if ((type & 0x80000000) != 0) Walk(h, root, (int)off, n + "/", r);
            else r.Add(new Entry { Path = n, Off = off, Size = size });
            if ((type & 0x40000000) != 0) return;
            i++;
        }
    }

    static void ReadFully(Stream s, byte[] b, int n)
    {
        for (int o = 0; o < n;)
        {
            int k = s.Read(b, o, n - o);
            if (k <= 0) throw new SetupError("Старый том обрывается. Нужна полная установка.");
            o += k;
        }
    }

    public static void AddCatalog(FileStream f, Dictionary<string, Src> to)
    {
        var h = new byte[296];
        ReadFully(f, h, 296);
        int count = BitConverter.ToInt32(h, 272), root = BitConverter.ToInt32(h, 288);
        if (root < 296 || count < 1 || root + count * 80L > f.Length) throw new SetupError("Старый том повреждён. Нужна полная установка.");
        var head = new byte[root + count * 80];
        f.Position = 0;
        ReadFully(f, head, head.Length);
        List<Entry> l;
        try { l = Parse(head); }
        catch (ArgumentException) { throw new SetupError("Старый том повреждён. Нужна полная установка."); }
        foreach (var e in l) to[e.Path] = new Src { F = f, Off = e.Off, Size = e.Size };
    }

    // Метка даты тома: при одинаковых файлах игра берёт из тома с более новой. 0 — не том
    public static uint Stamp(string file)
    {
        using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var h = new byte[296];
            if (f.Length < 296 || f.Read(h, 0, 296) < 296 || !Raw.GetString(h, 256, 8).StartsWith("PSVDSC")) return 0;
            return BitConverter.ToUInt32(h, 280);
        }
    }

    public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

    static void Make(Vol v, string dst, Dictionary<string, Src> src, Action<long> done, Func<bool> cancel)
    {
        byte[] head = Res("r_" + v.Name + ".gz"), buf = new byte[1 << 20];
        var list = Parse(head);
        list.Sort((a, b) => a.Off.CompareTo(b.Off));
        long pos = head.Length;
        using (var h = new SHA256Cng())
        using (var w = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            w.Write(head, 0, head.Length);
            h.TransformBlock(head, 0, head.Length, null, 0);
            done(head.Length);
            foreach (var e in list)
            {
                if (cancel()) throw new SetupError("Отменено. Ничего не изменилось.");
                Src s;
                if (e.Off != pos || !src.TryGetValue(e.Path, out s) || s.Size != e.Size) throw new SetupError("Старые тома не подходят для " + v.File + " (" + e.Path + "). Нужна полная установка.");
                if (s.F.Position != s.Off) s.F.Position = s.Off;
                for (long left = e.Size; left > 0;)
                {
                    int n = (int)Math.Min(left, buf.Length);
                    ReadFully(s.F, buf, n);
                    w.Write(buf, 0, n);
                    h.TransformBlock(buf, 0, n, null, 0);
                    left -= n;
                    done(n);
                }
                pos += e.Size;
            }
            h.TransformFinalBlock(buf, 0, 0);
            if (pos != v.Size || Hex(h.Hash) != v.Sha) throw new SetupError("Том " + v.File + " собрался с ошибкой: старые тома повреждены. Нужна полная установка.");
        }
    }

    // Собрать тома make из Core и голосов первой сборки в папку tmp. find — где лежит старый том
    public static void MakeAll(List<Vol> make, string tmp, Func<string, string> find, Action<int, string> progress, Func<bool> cancel)
    {
        if (make.Count == 0) return;
        var open = new List<FileStream>();
        try
        {
            Dictionary<string, Src> core = new Dictionary<string, Src>(), voice = new Dictionary<string, Src>();
            foreach (string n in new[] { "A2RU_Core.mod", "A2RU_Voice1.mod", "A2RU_Voice2.mod", "A2RU_Voice3.mod" })
            {
                var f = new FileStream(find(n), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                open.Add(f);
                AddCatalog(f, n == "A2RU_Core.mod" ? core : voice);
            }
            long total = make.Sum(v => v.Size), ready = 0;
            int last = -1;
            for (int i = 0; i < make.Count; i++)
            {
                string what = "Раскладываю файлы: том " + (i + 1) + " из " + make.Count + "...";
                Make(make[i], Path.Combine(tmp, make[i].File), make[i].Name.StartsWith("Voice") ? voice : core, n =>
                {
                    ready += n;
                    int p = (int)(ready * 98 / total);
                    if (p != last) progress(last = p, what);
                }, cancel);
            }
        }
        finally { foreach (var f in open) f.Dispose(); }
    }

    // Антивирус может на секунду придержать только что записанный файл
    public static void Retry(Action a)
    {
        for (int i = 0; ; i++)
            try { a(); return; }
            catch (Exception e) { if (i >= 20 || !(e is IOException || e is UnauthorizedAccessException)) throw; Thread.Sleep(250); }
    }

    public static void Move(string from, string to)
    {
        File.SetAttributes(from, FileAttributes.Normal);
        Retry(() => File.Move(from, to));
    }
}

// Чужие тома, которые заменяют текст и скрипты мода (другой перевод). Игра подключает всё из Data сама, пункт стартера не нужен.
// Текстуры и модели не считаем: их кладут намеренно
static class Alien
{
    static readonly string[] Names = { "/_COMPILED/GOTHIC.DAT", "/_COMPILED/MENU.DAT", "/CUTSCENE/OU.BIN" };
    const string Aside = "Data\\Отключено";

    public static List<string> Find(string g)
    {
        var r = new List<string>();
        uint ours = (2103u - 1980) << 25 | 1 << 21 | 1 << 16; // метка A2_Main.mod, пока он не стоит
        try
        {
            string main = Updater.Find(g, "Data\\modvdf\\A2_Main.mod");
            uint x = main == null ? 0 : Vdf.Stamp(main);
            if (x > 0) ours = x; // испорчен — сравниваем с обычной
        }
        catch (IOException) { }
        foreach (string d in new[] { "Data", "Data\\Plugins" })
        {
            string dir = Path.Combine(g, d);
            if (!Directory.Exists(dir)) continue;
            foreach (string f in Directory.GetFiles(dir))
            {
                string n = Path.GetFileName(f);
                if (!Regex.IsMatch(n, @"\.(vdf|mod)$", RegexOptions.IgnoreCase) || n.StartsWith("A2_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("A2RU_", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (Vdf.Stamp(f) < ours) continue; // старее нашего — не мешает; при равных кто победит, неизвестно
                    var files = new Dictionary<string, Vdf.Src>();
                    using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) Vdf.AddCatalog(s, files);
                    if (files.Keys.Any(k => Names.Any(x => ("/" + k).EndsWith(x)))) r.Add(Path.Combine(d, n));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SetupError) { } // не разобрали — не нам и судить
            }
        }
        return r;
    }

    public static string Text(List<string> l) { return "В папке игры лежит " + string.Join(", ", l.ToArray()) + ". " + (l.Count > 1 ? "Эти файлы заменяют" : "Этот файл заменяет") + " текст и скрипты мода своими."; }

    // Убрать в сторону, не удаляя. Возвращает папку
    public static string Move(string g, List<string> l)
    {
        Engine.EnsureNotRunning(g);
        string to = Path.Combine(g, Aside);
        Directory.CreateDirectory(to);
        foreach (string rel in l)
        {
            string n = Path.GetFileNameWithoutExtension(rel), x = Path.GetExtension(rel), dst = Path.Combine(to, n + x);
            for (int i = 2; File.Exists(dst); i++) dst = Path.Combine(to, n + " (" + i + ")" + x);
            Vdf.Move(Path.Combine(g, rel), dst);
        }
        return Aside;
    }
}

static class Converter
{
    const string MV = "Data\\modvdf\\";
    static readonly List<Vol> vols = new List<Vol>(), old = new List<Vol>(), ogg = new List<Vol>();

    static Converter()
    {
        byte[] b = Vdf.Res("convert.txt");
        if (b == null) return; // сборка без рецептов: патч и макет в test_update.py
        foreach (string s in Encoding.UTF8.GetString(b).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var p = s.Split('|');
            if (p.Length < 3) continue;
            var v = new Vol { Kind = p[0], Name = p[1], Size = long.Parse(p[2]), Sha = p.Length > 3 ? p[3] : "" };
            (p[0] == "old" ? old : p[0] == "ogg" ? ogg : vols).Add(v);
        }
    }

    // Старый том; переименованный в прошлый, прерванный раз лежит уже под новым именем
    static string Find(string g, string name) { return Updater.Find(g, MV + name) ?? Updater.Find(g, MV + name.Replace("A2RU_", "A2_")); }

    // Стоит первая сборка, и все её тома на месте
    public static bool Fits(string g) { return old.Count > 0 && Engine.IsInstalled(g) && old.All(x => Engine.Len(Find(g, x.Name) ?? "") == x.Size); }

    // Голоса остались от первой сборки
    public static bool OldVoice(string g) { return Updater.Find(g, MV + "A2_VoiceRU3.mod") != null; }

    // Тома голосов первой сборки целы (Updater.Check)
    public static bool VoiceOk(string g, Func<bool> cancel, Action<long> done)
    {
        foreach (var v in vols.Where(x => x.Name.StartsWith("VoiceRU")))
        {
            if (!Updater.Same(Updater.Find(g, MV + v.File) ?? "", v.Size, v.Sha, cancel)) return false;
            done(v.Size);
        }
        return true;
    }
    public static long VoiceSize { get { return vols.Where(x => x.Name.StartsWith("VoiceRU")).Sum(x => x.Size); } }

    // В релизе m русские голоса те же, что в первой сборке, только в Ogg: заменять их незачем
    public static bool Same(Manifest m) { return ogg.Count > 0 && ogg.All(v => m.Packs.Any(p => p.Files.Any(f => f.Path == MV + v.File && f.Sha == v.Sha))); }

    public static bool Voice(Part p) { return Regex.IsMatch(p.Id, "^A2_VoiceRU[0-9]"); }

    // Пункт русской озвучки: третий том после второго
    public static void Fix(string file, string rel)
    {
        if (!Regex.IsMatch(rel, @"(?i)^System\\Archolos2_RU\w*\.ini$")) return;
        string s = File.ReadAllText(file, Vdf.Raw);
        if (s.Contains("A2_VoiceRU3.mod")) return;
        string t = new Regex(@"(?im)^(VDF=[^\r\n]*?A2_VoiceRU2\.mod)").Replace(s, "$1  A2_VoiceRU3.mod", 1);
        if (t == s) throw new SetupError("В файле " + rel + " нет тома A2_VoiceRU2.mod.");
        File.WriteAllText(file, t, Vdf.Raw);
    }

    static Vol Local(Part p) { return p.Files.Count != 1 ? null : vols.FirstOrDefault(v => p.Files[0].Path == MV + v.File && p.Files[0].Sha == v.Sha); }

    // Чего в старых томах нет
    static List<Part> Rest(Manifest m, ICollection<string> v) { bool same = Same(m); return Voices.Packs(m, v).Where(p => Local(p) == null && !(same && Voice(p))).ToList(); }

    // Тома, которые выйдут из старых
    static List<Vol> Use(Manifest m, ICollection<string> v)
    {
        bool ru = Same(m) && v.Contains("RU");
        return vols.Where(x => m.Packs.Any(p => Local(p) == x) || ru && x.Name.StartsWith("VoiceRU")).ToList();
    }

    // Сколько займёт мод и хватит ли места на время перекладки
    public static long Size(Manifest m, ICollection<string> v) { return Use(m, v).Sum(x => x.Size) + Voices.Bytes(Rest(m, v), v); }
    public static string Space(string g, Manifest m, ICollection<string> v) { var r = Rest(m, v); return Engine.Room(g, Updater.ToLoad(r), Use(m, v).Where(x => x.Kind == "make").Sum(x => x.Size) + r.Sum(p => p.Bytes)); }

    public static long ToLoad(Manifest m, ICollection<string> v) { return Updater.ToLoad(Rest(m, v)); }

    // Предлагать: стоит первая сборка, и так качать меньше. Вся база лежит рядом (data) — полная установка лучше
    public static bool Offer(string g, Manifest m) { return m != null && Fits(g) && Engine.Installed(g) != m.Mod.ToString() && ToLoad(m, Voices.Default) < Updater.ToLoad(Voices.Packs(m, Voices.Default)); }

    public static void Run(Engine eng, string g, Manifest m, Action<int, string> progress)
    {
        if (!Fits(g)) throw new SetupError("Тома первой сборки отсутствуют или изменены. Нужна полная установка.");
        if (Engine.NoBin != null) throw new SetupError(Engine.NoBin);
        eng.Fit(m);
        if (!Engine.CanWrite(g)) throw new SetupError("Нет прав на запись в папку игры.");
        Engine.EnsureNotRunning(g);
        progress(0, "Подготовка...");
        bool same = Same(m);
        var voice = eng.Want(g);
        var rest = Rest(m, voice);
        var use = Use(m, voice);
        var make = use.Where(v => v.Kind == "make").ToList();
        string tmp = Path.Combine(Engine.OwnDir(g), Engine.Tmp), pack = Path.Combine(tmp, "new"), no;
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true); // остаток прерванной попытки
        if ((no = Space(g, m, voice)) != null) throw new SetupError(no);
        Func<bool> cancel = () => eng.Cancel;
        var arcs = Updater.Fetch(rest, progress, cancel);
        bool whole = true; // всё возвращено на место: временную папку можно удалить
        try
        {
            Directory.CreateDirectory(pack);
            foreach (string a in arcs) Engine.Extract(Path.Combine(Engine.ExeDir, "bin\\7z.exe"), a, pack, (p, s) => { }, cancel);
            var files = rest.SelectMany(p => p.Files).Where(f => !Voices.Skip(voice, f.Path)).ToList();
            foreach (var f in files)
            {
                string p = Path.Combine(pack, f.Path);
                if (!Updater.Same(p, f.Size, f.Sha, cancel)) throw new SetupError("Контрольная сумма не сошлась: " + f.Path + ". Мод не тронут.");
                if (same) Fix(p, f.Path);
            }
            Vdf.MakeAll(make, tmp, n => Find(g, n), progress, cancel);
            if (eng.Cancel) throw new SetupError("Отменено. Ничего не изменилось.");
            Engine.EnsureNotRunning(g); // пока раскладывали, игру могли запустить, а тома — переехать

            // Замена: всё обратимо, пока не удалены старые тома. patch.txt — последним: по нему видно, что дошло до конца
            progress(99, "Меняю тома...");
            // Тома, лежащие в Data, стартер не вернул после падения игры: новые — туда же
            string dir = Path.GetDirectoryName(Find(g, "A2RU_Core.mod"));
            var put = use.Select(v => new[] { v.Kind == "make" ? Path.Combine(tmp, v.File) : Find(g, "A2RU_" + v.Name + ".mod"), Path.Combine(dir, v.File), MV + v.File }).ToList();
            put.AddRange(files.OrderBy(f => f.Path.EndsWith("\\patch.txt")).Select(f => new[] { Path.Combine(pack, f.Path), f.Path.StartsWith(MV) ? Path.Combine(dir, Path.GetFileName(f.Path)) : Path.Combine(g, f.Path), f.Path }));
            var undo = new Stack<Action>();
            try
            {
                int n = 0;
                foreach (var x in put)
                {
                    string from = x[0], to = x[1];
                    if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (string p in Engine.Places(g, x[2]))
                        if (File.Exists(p) && !string.Equals(p, from, StringComparison.OrdinalIgnoreCase))
                        {
                            string back = Path.Combine(tmp, "old_" + n++), place = p;
                            Vdf.Move(place, back);
                            undo.Push(() => Vdf.Move(back, place));
                        }
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    Vdf.Move(from, to);
                    undo.Push(() => Vdf.Move(to, from));
                }
            }
            catch
            {
                progress(99, "Возвращаю всё как было...");
                while (undo.Count > 0) try { undo.Pop()(); } catch (Exception) { whole = false; }
                throw;
            }
        }
        finally
        {
            if (whole) try { Vdf.Retry(() => { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }); } catch (Exception) { }
        }
        // Старые тома больше не прописаны; не удалится — уберёт переустановка или удаление мода
        foreach (string n in old.Select(x => x.Name).Concat(new[] { "A2RU_Patch.mod" }))
            foreach (string f in Engine.Places(g, MV + n))
                try { Engine.Del(f); } catch (Exception) { }
        try { eng.Drop(g, voice); } catch (Exception) { } // пункт русской озвучки, если её сняли
        AddonSet.SetFov(g);
        Engine.PutUninstaller(g);
        Updater.Clean();
        progress(100, "Готово.");
    }
}
