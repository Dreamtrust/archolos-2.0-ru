// Обновления через GitHub Releases: Manifest — список из последнего релиза, Plan — чего не хватает здесь, Updater — загрузка и замена. Без окон.
// Собирает релиз release.py, тест — test_update.py. Формат manifest.txt — там же, в release.py.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// Файл релиза: Ref — «тег/имя» (архив может лежать в прежнем релизе), Size и Sha — его размер и SHA-256.
// Дополнение: Key — MD5 главного файла, Bytes — размер файлов. Архив базы: Since — с какой версии сборки он такой, Files — что внутри
class Part
{
    public string Id, Key, Name, Ref, Sha;
    public long Bytes, Size;
    public Version Since;
    public readonly List<Item> Files = new List<Item>();
    public string File { get { return Ref.Substring(Ref.IndexOf('/') + 1); } }
}

// Обрыв или нет сети: можно продолжить с того же места
class NetError : SetupError { public NetError(string m) : base(m) { } }

class Manifest
{
    public Version SetupVer, Mod;
    public Part Setup, List;
    public readonly List<Part> Addons = new List<Part>(), Packs = new List<Part>();
    public string Changes = "";

    // Имена из сети: буквы, цифры, «_», «-» и точки между ними. Ни пути, ни «..», ни адреса так не записать
    const string Safe = @"[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)*";

    static string Take(string s, string mask)
    {
        if (!Regex.IsMatch(s, @"\A(?:" + mask + @")\z")) throw new FormatException();
        return s;
    }

    static long Num(string s) { return long.Parse(Take(s, "[0-9]{1,12}")); }

    static Part Get(string[] p, int i)
    {
        return new Part { Ref = Take(p[i], Safe + "/" + Safe), Size = Num(p[i + 1]), Sha = Take(p[i + 2], "[0-9a-f]{64}") };
    }

    public static Manifest Parse(string text)
    {
        var m = new Manifest();
        try
        {
            var l = text.Replace("\r", "").Split('\n');
            if (l[0] != "A2RU-UPDATE 1") throw new FormatException();
            foreach (string s in l.Skip(1))
            {
                var p = s.Split('|'); Part x;
                if (s.StartsWith("+")) m.Changes += (m.Changes == "" ? "" : "\r\n") + s.Substring(1);
                else if (p[0] == "setup") { m.SetupVer = Version.Parse(p[1]); m.Setup = Get(p, 2); }
                else if (p[0] == "mod") m.Mod = Version.Parse(p[1]);
                else if (p[0] == "list") { m.List = Get(p, 2); m.List.Key = Take(p[1], "[0-9a-f]{64}"); }
                else if (p[0] == "addon")
                {
                    m.Addons.Add(x = Get(p, 4));
                    x.Id = Take(p[1], "[A-Za-z0-9_]+"); x.Key = Take(p[2], "[0-9a-f]{32}"); x.Bytes = Num(p[3]); x.Name = p[7];
                }
                else if (p[0] == "pack")
                {
                    m.Packs.Add(x = Get(p, 3));
                    x.Id = Take(p[1], "A2_[A-Za-z0-9]+"); x.Since = Version.Parse(p[2]);
                    if (x.File != x.Id + ".7z") throw new FormatException();
                }
                else if (p[0] == "file") // из архива над ней; путь ещё сверяется со списком файлов сборки — Engine.Fit
                {
                    x = m.Packs[m.Packs.Count - 1];
                    x.Files.Add(new Item { Path = Take(p[1], @"[\w -]+(\.[\w-]+)*(\\[\w -]+(\.[\w-]+)*)*"), Size = Num(p[2]), Sha = Take(p[3], "[0-9a-f]{64}") });
                    x.Bytes += x.Files[x.Files.Count - 1].Size;
                }
            }
            if (m.Mod == null || (m.List == null && m.Addons.Count > 0)) throw new FormatException();
            return m;
        }
        catch (Exception e)
        {
            if (e is FormatException || e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException) throw new SetupError("Список обновлений повреждён или не подходит этому установщику.");
            throw;
        }
    }
}

// Что обновилось: сам установщик, дополнения рядом с ним, мод в папке g
class Plan
{
    public readonly Manifest M;
    public readonly bool Setup, List, Mod;
    public readonly List<Part> Addons = new List<Part>(), Packs = new List<Part>();

    public Plan(Manifest m, string g)
    {
        M = m;
        Setup = m.SetupVer > Assembly.GetExecutingAssembly().GetName().Version;
        if (AddonSet.Available && m.List != null)
        {
            var have = new List<Addon>();
            try { have = Addon.Load(AddonSet.Dir); AddonSet.Mark(g, have); }
            catch (Exception) { } // повреждённый addons.txt заменим целиком
            foreach (var x in m.Addons)
            {
                var a = have.FirstOrDefault(h => h.Id == x.Id);
                // Архива нет и дополнение не стоит — незачем и качать: скачается, если его выберут
                if (a != null && (a.Md5 != x.Key || a.Files.Sum(f => f.Size) != x.Bytes) && (a.Installed || File.Exists(Path.Combine(AddonSet.Dir, x.Id + ".7z")))) Addons.Add(x);
            }
            List = Addons.Count > 0 || !Updater.Same(Path.Combine(AddonSet.Dir, "addons.txt"), -1, m.List.Key);
        }
        Version ver;
        // Нет A2_Main.mod — раскладка первой базы: её меняет только полная установка
        if (m.Packs.Count == 0 || !Engine.IsInstalled(g) || !Version.TryParse(Engine.Installed(g), out ver) || ver >= m.Mod || Updater.Find(g, "Data\\modvdf\\A2_Main.mod") == null || Converter.Fits(g)) return;
        Mod = true;
        // Голоса первой сборки (Convert.cs): пока в релизе те же реплики — не трогаем; сменились — нужен весь новый набор
        bool old = Converter.OldVoice(g), keep = old && Converter.Same(m);
        var voice = Voices.Have(g); // чего игрок не ставил, то и не качаем
        Packs = Voices.Packs(m, voice).Where(p => !(keep && Converter.Voice(p)) && (p.Since > ver || old && Converter.Voice(p) || p.Files.Any(f => !Voices.Skip(voice, f.Path) && Updater.Find(g, f.Path) == null))).ToList();
    }

    public bool Any { get { return Setup || List || Mod; } }

    public string Text
    {
        get
        {
            var l = new List<string>();
            if (Setup) l.Add("установщик");
            if (Addons.Count > 0) l.Add(string.Join(", ", Addons.Select(x => x.Name).ToArray()));
            else if (List) l.Add("список плагинов");
            if (Mod) l.Add("мод до " + M.Mod);
            long n = (Setup ? M.Setup.Size : 0) + (List ? M.List.Size : 0) + Addons.Sum(x => x.Size) + Updater.ToLoad(Packs);
            string s = Any ? "Вышли обновления: " + string.Join("; ", l.ToArray()) + ". Скачать " + Math.Max(1, n >> 20) + " МБ." : "";
            string c = M.Changes.Length > 260 ? M.Changes.Substring(0, 260) + "..." : M.Changes;
            return s == "" || c == "" ? s : s + "\r\n" + c;
        }
    }
}

static class Updater
{
    // Публичный репозиторий с релизами: https://github.com/<владелец>/<имя>. Пусто — установщик в сеть не ходит вовсе
    static readonly string Repo = "https://github.com/Dreamtrust/archolos-2.0-ru";

    static Uri home;
    static string[] args = new string[0];

    // /from:http://127.0.0.1:<порт>/<…> — только для test_update.py
    public static void Init(string[] a, string from)
    {
        args = a;
        Uri u;
        if (from != null) { if (Uri.TryCreate(from, UriKind.Absolute, out u) && u.Scheme == "http" && u.Host == "127.0.0.1") home = u; }
        else if (Uri.TryCreate(Repo, UriKind.Absolute, out u) && u.Scheme == "https" && u.Host == "github.com") home = u;
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2: сам .NET 4 его не включает
        try { Engine.Del(Old); } // остался от самообновления
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static bool On { get { return home != null; } }
    public static volatile Manifest News; // последний прочитанный список релиза
    static string Exe { get { return System.Windows.Forms.Application.ExecutablePath; } }
    static string Old { get { return Exe + ".old"; } }

    // Свой репозиторий, а после его перенаправления — хранилище файлов GitHub
    static bool Allowed(Uri u)
    {
        if (u.Scheme == home.Scheme && u.Authority == home.Authority && u.AbsolutePath.StartsWith(home.AbsolutePath.TrimEnd('/') + "/releases/", StringComparison.OrdinalIgnoreCase)) return true;
        return u.Scheme == "https" && u.IsDefaultPort && u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    // Скачать в to, продолжая с места from; файл целиком — не больше max байт
    static void Get(string path, long from, long max, int wait, Stream to, Action<long> got, Func<bool> cancel)
    {
        HttpWebRequest rq = null;
        string url = home.AbsoluteUri.TrimEnd('/') + "/releases/" + path;
        using (new Timer(x => { var r = rq; if (r != null && cancel()) r.Abort(); }, null, 200, 200)) // ждём сеть — отмена всё равно сразу
            try
            {
                for (int hop = 0; hop < 6; hop++)
                {
                    if (cancel()) throw new SetupError("Загрузка отменена.");
                    var u = new Uri(url);
                    if (!Allowed(u)) throw new SetupError("Сервер обновлений отправил на чужой адрес (" + u.Host + "). Загрузка остановлена.");
                    rq = (HttpWebRequest)WebRequest.Create(u);
                    rq.UserAgent = "Archolos2-Setup"; rq.AllowAutoRedirect = false; rq.Timeout = rq.ReadWriteTimeout = wait;
                    if (from > 0) rq.AddRange(from);
                    using (var rs = (HttpWebResponse)rq.GetResponse())
                    {
                        if ((int)rs.StatusCode >= 300) { url = new Uri(u, rs.Headers["Location"] ?? "").AbsoluteUri; continue; }
                        // Сервер вправе не продолжать, а отдать всё сначала (200)
                        if (rs.StatusCode == HttpStatusCode.PartialContent && !(rs.Headers["Content-Range"] ?? "").StartsWith("bytes " + from + "-")) throw new SetupError("Сервер обновлений отвечает неправильно.");
                        if (rs.StatusCode != HttpStatusCode.PartialContent) from = 0;
                        to.SetLength(from); to.Position = from;
                        long sum = from;
                        var buf = new byte[1 << 16]; int n;
                        bool fits = from + rs.ContentLength <= max;
                        if (fits)
                            using (var s = rs.GetResponseStream())
                                while ((n = s.Read(buf, 0, buf.Length)) > 0 && (sum += n) <= max)
                                {
                                    to.Write(buf, 0, n);
                                    if (got != null) got(sum);
                                }
                        if (fits && sum <= max) return;
                        rq.Abort();
                        throw new SetupError("Файл обновления больше заявленного. Загрузка остановлена.");
                    }
                }
                throw new SetupError("Сервер обновлений отвечает неправильно.");
            }
            catch (WebException e)
            {
                if (cancel()) throw new SetupError("Загрузка отменена.");
                var rs = e.Response as HttpWebResponse;
                if (rs == null) throw new NetError("Нет связи с сервером обновлений. Проверьте интернет и повторите.");
                string m = "Сервер обновлений не отдал файл (код " + (int)rs.StatusCode + "). Повторите позже.";
                throw (int)rs.StatusCode >= 500 ? new NetError(m) : new SetupError(m);
            }
            catch (IOException e)
            {
                if (cancel()) throw new SetupError("Загрузка отменена.");
                throw new NetError("Загрузка прервалась: " + e.Message);
            }
    }

    // Прочитать список релиза. Нет папки addons (маленький пакет) — заодно список дополнений с картинками
    public static void Refresh(int wait)
    {
        var ms = new MemoryStream();
        Get("latest/download/manifest.txt", 0, 1 << 18, wait, ms, null, () => false);
        var m = Manifest.Parse(Encoding.UTF8.GetString(ms.ToArray()));
        if (m.Setup == null) throw new SetupError("Список обновлений повреждён или не подходит этому установщику.");
        try { if (!AddonSet.Available && m.List != null && Engine.NoBin == null) Package(m, new List<Part>(), (p, s) => { }, () => false); }
        catch (SetupError) { } // мод ставится и без них
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        News = m;
    }

    static string Hash(string f, Func<bool> cancel)
    {
        using (var h = new SHA256Cng())
        using (var s = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var buf = new byte[1 << 20]; int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                if (cancel != null && cancel()) throw new SetupError("Установка отменена.");
                h.TransformBlock(buf, 0, n, null, 0);
            }
            h.TransformFinalBlock(buf, 0, 0);
            return BitConverter.ToString(h.Hash).Replace("-", "").ToLowerInvariant();
        }
    }

    // size < 0 — размер не важен
    public static bool Same(string f, long size, string sha, Func<bool> cancel = null)
    {
        try { return File.Exists(f) && (size < 0 || Engine.Len(f) == size) && Hash(f, cancel) == sha; }
        catch (IOException) { return false; }
    }

    static string PartOf(string file, Part x) { return file + "." + x.Sha.Substring(0, 8) + ".part"; }

    // keep — недокачанное оставить: в следующий раз загрузка продолжится
    static void Load(Part x, string say, string file, bool keep, Action<int, string> progress, Func<bool> cancel)
    {
        if (Same(file, x.Size, x.Sha, cancel)) return; // осталось от прерванного раза
        string part = PartOf(file, x);
        int was = -1, idle = 0;
        say = "Скачиваю: " + say + "...";
        progress(0, say);
        try
        {
            for (long have; (have = Math.Max(0, Engine.Len(part))) != x.Size; )
            {
                if (have > x.Size) { Engine.Del(part); have = 0; }
                string why = "Загрузка прервалась. Проверьте интернет и повторите.";
                try
                {
                    using (var f = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write))
                        Get("download/" + x.Ref, have, x.Size, 15000, f, sum => { int p = (int)(sum * 99 / x.Size); if (p != was) progress(was = p, say); }, cancel);
                }
                catch (NetError e) { why = e.Message; }
                // Оборвалось — продолжаем сами; три раза подряд без единого нового байта — сдаёмся
                if (Engine.Len(part) > have) { idle = 0; continue; }
                if (++idle == 3) throw new SetupError(why);
                for (int i = 0; i < 10 && !cancel(); i++) Thread.Sleep(100);
            }
            if (!Same(part, x.Size, x.Sha, cancel))
            {
                Engine.Del(part);
                throw new SetupError("Контрольная сумма не сошлась: " + x.File + ". Скачанное удалено, прежние файлы на месте.");
            }
            Engine.Del(file);
            File.Move(part, file);
        }
        catch (Exception e)
        {
            if (!keep) Engine.Del(part);
            else if (cancel()) throw new SetupError("Загрузка остановлена. Скачанное сохранено: в следующий раз она продолжится с этого места.");
            if (e is UnauthorizedAccessException) throw new SetupError(NoRights);
            throw;
        }
    }

    const string NoRights = "Нет прав на запись в папку установщика. Перенесите его папку в другое место, например на рабочий стол, или запустите от имени администратора.";

    // Скачанные архивы базы. После удачной установки не нужны — Clean; папку data не трогаем никогда
    static string Loaded { get { return Path.Combine(Engine.ExeDir, "Archolos2_download"); } }

    public static void Clean()
    {
        try
        {
            if (!Directory.Exists(Loaded)) return;
            foreach (string f in Directory.GetFiles(Loaded, "A2_*.7z*")) Engine.Del(f);
            if (Directory.GetFileSystemEntries(Loaded).Length == 0) Directory.Delete(Loaded);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Сколько байт ещё качать: архивы ищем по размеру, суммы проверит Fetch
    public static long ToLoad(IEnumerable<Part> packs)
    {
        long n = 0;
        foreach (var x in packs)
        {
            string f = Path.Combine(Loaded, x.File);
            if (Engine.Len(Path.Combine(Engine.DataDir, x.File)) == x.Size || Engine.Len(f) == x.Size) continue;
            n += x.Size - Math.Min(x.Size, Math.Max(0, Engine.Len(PartOf(f, x))));
        }
        return n;
    }

    // Архивы базы: лежащие в data и скачанные проверить, недостающие скачать. Возвращает пути в порядке packs
    public static List<string> Fetch(List<Part> packs, Action<int, string> progress, Func<bool> cancel)
    {
        var r = new List<string>();
        long all = Math.Max(1, packs.Sum(x => x.Size)), done = 0;
        foreach (var x in packs)
        {
            Action<int, string> show = (p, s) => progress((int)((done + x.Size * p / 100) * 99 / all), s);
            string f = Path.Combine(Engine.DataDir, x.File), what = x.Id + " (" + (r.Count + 1) + " из " + packs.Count + ")";
            show(0, "Проверяю: " + what + "...");
            if (!Same(f, x.Size, x.Sha, cancel))
            {
                var y = x;
                if (x.Ref.StartsWith("-/")) // архив из папки data повреждён; в релизе такой же может и быть
                {
                    try { if (On && News == null) Refresh(15000); } catch (SetupError) { }
                    y = News == null ? null : News.Packs.FirstOrDefault(n => n.Sha == x.Sha);
                    if (y == null) throw new SetupError("Повреждён или не найден файл data\\" + x.File + ". Скачайте его заново.");
                }
                f = Path.Combine(Loaded, x.File);
                try { Directory.CreateDirectory(Loaded); } catch (UnauthorizedAccessException) { throw new SetupError(NoRights); }
                Load(y, what, f, true, show, cancel);
            }
            r.Add(f);
            done += x.Size;
        }
        return r;
    }

    // Архивы выбранных дополнений, которых нет в папке addons
    public static void FetchAddons(IEnumerable<Addon> list, Action<int, string> progress, Func<bool> cancel)
    {
        foreach (var a in list)
        {
            string f = Path.Combine(AddonSet.Dir, a.Id + ".7z");
            if (File.Exists(f)) continue;
            // Версия — только та, что описана в нашем addons.txt
            var x = News == null ? null : News.Addons.FirstOrDefault(n => n.Id == a.Id && n.Key == a.Md5 && n.Bytes == a.Files.Sum(i => i.Size));
            if (x == null) throw new SetupError("Нет файла addons\\" + a.Id + ".7z. " + (On ? "Проверьте интернет и нажмите «Проверить обновления»." : "Скачайте или распакуйте пакет целиком."));
            Load(x, a.Name, f, false, progress, cancel);
        }
    }

    // Прежний файл отходит в сторону и возвращается, если новый не встал
    static void Swap(string fresh, string dst, string aside)
    {
        Engine.Del(aside);
        bool had = File.Exists(dst);
        if (had) File.Move(dst, aside);
        try { File.Move(fresh, dst); }
        catch { if (had) File.Move(aside, dst); throw; }
    }

    // Где лежит файл мода: том бывает в Data и в Data\modvdf
    public static string Find(string g, string rel) { return Engine.Places(g, rel).FirstOrDefault(f => File.Exists(f)); }

    // Выполнить план. true — заменён сам установщик: его надо перезапустить (Restart), остальное сделает новый
    public static bool Apply(Plan p, Engine eng, string g, Action<int, string> progress, Func<bool> cancel)
    {
        bool inst = Engine.IsInstalled(g);
        string z = Path.Combine(Engine.ExeDir, "bin\\7z.exe");
        try
        {
            if (p.Setup)
            {
                string fresh = Exe + ".new";
                Load(p.M.Setup, "установщик", fresh, false, progress, cancel);
                Version v = null;
                try { v = AssemblyName.GetAssemblyName(fresh).Version; } catch (BadImageFormatException) { }
                if (v != p.M.SetupVer) { Engine.Del(fresh); throw new SetupError("Новый установщик не той версии, что в списке обновлений. Оставлен прежний."); }
                Swap(fresh, Exe, Old);
                return true;
            }
            if (p.List) Package(p.M, p.Addons, progress, cancel);
        }
        catch (UnauthorizedAccessException) { throw new SetupError(NoRights); }
        if (!inst) return false;
        if (!Engine.CanWrite(g)) throw new SetupError("Нет прав на запись в папку игры.");
        if (p.Mod) Mod(p, eng, z, g, progress, cancel);
        if (AddonSet.Available)
        {
            var add = Addon.Load(AddonSet.Dir);
            AddonSet.Mark(g, add);
            AddonSet.Apply(g, add, progress, cancel); // выбор прежний, устаревшее обновится
        }
        eng.AddonsDone(g);
        return false;
    }

    // Папка addons: сначала скачать всё, потом подменить, чтобы список и архивы не разошлись
    static void Package(Manifest m, List<Part> addons, Action<int, string> progress, Func<bool> cancel)
    {
        string list = Path.Combine(AddonSet.Dir, "list.new");
        string no = Engine.Room(null, m.List.Size + addons.Sum(x => x.Size), 0);
        if (no != null) throw new SetupError(no);
        Directory.CreateDirectory(AddonSet.Dir);
        foreach (var x in addons)
            if (!Same(Path.Combine(AddonSet.Dir, x.Id + ".7z"), x.Size, x.Sha)) Load(x, x.Name, Path.Combine(AddonSet.Dir, x.Id + ".7z.new"), false, progress, cancel);
        Load(m.List, "список плагинов", list, false, progress, cancel);
        foreach (var x in addons)
        {
            string f = Path.Combine(AddonSet.Dir, x.Id + ".7z");
            if (!File.Exists(f + ".new")) continue;
            Swap(f + ".new", f, f + ".old");
            Engine.Del(f + ".old");
        }
        Engine.Extract(Path.Combine(Engine.ExeDir, "bin\\7z.exe"), list, AddonSet.Dir, null, () => false);
        Engine.Del(list);
    }

    // «Проверить файлы»: что в установленном моде потеряно или испорчено. m — список той же сборки. Файлы игры не трогает
    public static List<Item> Check(string g, Manifest m, Action<int, string> progress, Func<bool> cancel, out int count)
    {
        if (m == null || m.Mod.ToString() != Engine.Installed(g)) throw new SetupError("Чтобы проверить файлы, нужен список именно этой сборки. " + (m == null ? "Проверьте интернет и повторите." : "Сначала обновите мод."));
        Engine.EnsureNotRunning(g); // занятый файл иначе сошёл бы за испорченный
        var have = Voices.Have(g);
        bool old = Converter.OldVoice(g);
        var bad = new List<Item>();
        var files = m.Packs.SelectMany(p => p.Files).Where(f => !Voices.Skip(have, f.Path)).ToList();
        Func<Item, bool> ru = f => f.Path.StartsWith("Data\\modvdf\\A2_VoiceRU", StringComparison.OrdinalIgnoreCase);
        long all = Math.Max(1, files.Where(f => !(old && ru(f))).Sum(f => f.Size) + (old ? Converter.VoiceSize : 0)), done = 0;
        Action<long> step = n => { done += n; progress((int)(done * 99 / all), "Проверяю файлы мода..."); };
        progress(0, "Проверяю файлы мода...");
        count = files.Count;
        foreach (var f in files)
        {
            if (cancel()) throw new SetupError("Проверка остановлена.");
            if (old && ru(f)) continue;
            string d = Find(g, f.Path);
            // .ini дописывают игра и плагины: другая сумма — ещё не поломка
            bool ok = f.Path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ? d != null && Engine.Len(d) > 0 : d != null && Same(d, f.Size, f.Sha, cancel);
            if (!ok) bad.Add(f);
            step(f.Size);
        }
        // Голоса первой сборки поодиночке взять неоткуда: испорчен один — нужен весь новый набор и пункты под него
        if (old && !Converter.VoiceOk(g, cancel, step)) bad.AddRange(files.Where(f => !bad.Contains(f) && (ru(f) || f.Path.StartsWith("System\\Archolos2_RU", StringComparison.OrdinalIgnoreCase))));
        return bad;
    }

    static List<Part> With(Manifest m, List<Item> files) { return m.Packs.Where(p => p.Files.Any(files.Contains)).ToList(); }
    public static long ToRepair(Manifest m, List<Item> bad) { return ToLoad(With(m, bad)); }

    // Заменить только то, что нашёл Check
    public static void Repair(Engine eng, string g, Manifest m, List<Item> bad, Action<int, string> progress, Func<bool> cancel)
    {
        if (bad.Count == 0) return;
        if (Engine.NoBin != null) throw new SetupError(Engine.NoBin);
        if (!Engine.CanWrite(g)) throw new SetupError("Нет прав на запись в папку игры.");
        bool old = Converter.OldVoice(g), voice = old && bad.Any(f => f.Path.StartsWith("Data\\modvdf\\A2_VoiceRU", StringComparison.OrdinalIgnoreCase));
        Swap(m, With(m, bad), bad.Contains, false, old && !voice, eng, Path.Combine(Engine.ExeDir, "bin\\7z.exe"), g, "Исправляю: ", progress, cancel);
        if (voice) foreach (string v in Engine.Places(g, "Data\\modvdf\\A2_VoiceRU3.mod")) Engine.Del(v);
    }

    // Мод: скачать всё, что изменилось, потом заменить файл за файлом; patch.txt — последним, по нему видно, что обновление дошло до конца
    static void Mod(Plan p, Engine eng, string z, string g, Action<int, string> progress, Func<bool> cancel)
    {
        Engine.EnsureNotRunning(g);
        progress(0, "Проверяю установленные файлы...");
        bool old = Converter.OldVoice(g), keep = old && Converter.Same(p.M);
        // Заменённое в прошлый, прерванный раз не качаем снова
        var have = Voices.Have(g);
        Func<Item, bool> stale = f => { if (Voices.Skip(have, f.Path)) return false; string d = Find(g, f.Path); return d == null || !Same(d, f.Size, f.Sha, cancel); };
        Swap(p.M, p.Packs.Where(x => x.Files.Any(stale)).ToList(), stale, old, keep, eng, z, g, "Обновляю: ", progress, cancel);
    }

    // Файлы stale из архивов packs — на место прежних. old, keep — голоса первой сборки: стоят, остаются
    static void Swap(Manifest m, List<Part> packs, Func<Item, bool> stale, bool old, bool keep, Engine eng, string z, string g, string verb, Action<int, string> progress, Func<bool> cancel)
    {
        eng.Fit(m);
        if (packs.Count > 0)
        {
            long grow = packs.SelectMany(x => x.Files).Sum(f => Math.Max(0, f.Size - Math.Max(0, Engine.Len(Find(g, f.Path) ?? ""))));
            string no = Engine.Room(g, ToLoad(packs), packs.Max(x => x.Bytes) + grow);
            if (no != null) throw new SetupError(no);
        }
        var arcs = Fetch(packs, progress, cancel);
        string tmp = Path.Combine(Engine.OwnDir(g), Engine.Tmp, "update"); // остаток уберёт и обычное удаление
        try
        {
            for (int i = 0; i < packs.Count; i++)
            {
                Directory.CreateDirectory(tmp);
                string say = verb + packs[i].Id + "...";
                progress(0, say);
                Engine.Extract(z, arcs[i], tmp, (n, s) => progress(n, say), cancel);
                foreach (var f in packs[i].Files.OrderBy(x => x.Path.EndsWith("\\patch.txt")))
                {
                    if (!stale(f)) continue;
                    string fresh = Path.Combine(tmp, f.Path);
                    if (!Same(fresh, f.Size, f.Sha, cancel)) throw new SetupError("Контрольная сумма не сошлась: " + f.Path + ". Прежний файл на месте.");
                    if (keep) Converter.Fix(fresh, f.Path);
                    Engine.EnsureNotRunning(g); // пока качали, игру могли запустить, а тома — переехать
                    string dst = Find(g, f.Path) ?? Path.Combine(g, f.Path);
                    // Новые голоса и пункты уже на месте, третий том старых больше не нужен
                    if (old && !keep && f.Path.EndsWith("\\patch.txt")) foreach (string v in Engine.Places(g, "Data\\modvdf\\A2_VoiceRU3.mod")) Engine.Del(v);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    Swap(fresh, dst, fresh + ".old");
                    Engine.Del(fresh + ".old");
                }
            }
        }
        finally
        {
            try
            {
                // *.old здесь — прежний файл, который не удалось вернуть на место: его не удаляем
                if (Directory.Exists(tmp) && Directory.GetFiles(tmp, "*.old", SearchOption.AllDirectories).Length == 0)
                {
                    Directory.Delete(tmp, true);
                    Directory.Delete(Path.GetDirectoryName(tmp)); // не пуста — в ней остаток патча, не наше
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Clean();
    }

    // Запустить новый Setup.exe с теми же ключами; g — папка, выбранная в окне
    public static void Restart(string g)
    {
        var l = args.Where(x => !x.StartsWith("/dir:", StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrEmpty(g)) l.Add("/dir:" + g);
        // «\» перед закрывающей кавычкой её бы съела
        string s = string.Join(" ", l.Select(x => "\"" + (x.EndsWith("\\") ? x + "\\" : x) + "\"").ToArray());
        Process.Start(new ProcessStartInfo(Exe, s) { UseShellExecute = false });
    }
}
