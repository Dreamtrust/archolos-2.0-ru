// Озвучка: какие голоса стоят, что для них нужно, добавить и убрать позже (решение USER 2026-12-26: русская по умолчанию, польская по желанию, хотя бы одна).
// Отдельной записи о выборе нет: он виден по томам A2_VoiceRU*/PL* и пунктам Archolos2_RU*/PL*.ini, поэтому обновление и переустановка его сохраняют.
// A2_VoiceNew (новые реплики, только польские) нужен обеим озвучкам и считается общим.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

static class Voices
{
    public static readonly string[] All = { "RU", "PL" };
    public static List<string> Default { get { return new List<string> { "RU" }; } }

    // Чей файл: RU, PL или null — общий
    static string Lang(string path)
    {
        var m = Regex.Match(path, @"^(?:Data\\modvdf\\A2_Voice(RU|PL)[0-9]\.mod|System\\Archolos2_(RU|PL)(?:_\w+)?\.ini)$", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[1].Value + m.Groups[2].Value).ToUpperInvariant() : null;
    }

    // Файл не нужен при выборе v
    public static bool Skip(ICollection<string> v, string path) { string l = Lang(path); return l != null && !v.Contains(l); }

    public static bool Need(ICollection<string> v, Part p) { return p.Files.Any(f => !Skip(v, f.Path)); }
    public static List<Part> Packs(Manifest m, ICollection<string> v) { return m.Packs.Where(p => Need(v, p)).ToList(); }
    public static long Bytes(IEnumerable<Part> packs, ICollection<string> v) { return packs.SelectMany(p => p.Files).Where(f => !Skip(v, f.Path)).Sum(f => f.Size); }

    // Что стоит. Пункта или одного из томов хватает: потерянное вернёт обновление. Не видно ничего — русская
    public static List<string> Have(string g)
    {
        var r = All.Where(l => Updater.Find(g, "System\\Archolos2_" + l + ".ini") != null || Updater.Find(g, "Data\\modvdf\\A2_Voice" + l + "1.mod") != null || Updater.Find(g, "Data\\modvdf\\A2_Voice" + l + "2.mod") != null).ToList();
        return r.Count > 0 ? r : Default;
    }

    // Ключ /voice:RU,PL
    public static List<string> Parse(string s)
    {
        var r = s.ToUpperInvariant().Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
        if (r.Count == 0 || r.Any(x => Array.IndexOf(All, x) < 0)) throw new SetupError("Озвучка: RU, PL или RU,PL.");
        return r;
    }

    // Каких файлов не хватает для выбора v. Голоса первой сборки (Convert.cs) — другой набор, с релизом их не сверяем
    static List<Item> Missing(string g, Manifest m, ICollection<string> v)
    {
        bool old = Converter.OldVoice(g);
        return m.Packs.SelectMany(p => p.Files).Where(f => { string l = Lang(f.Path); return l != null && v.Contains(l) && !(old && l == "RU") && Updater.Find(g, f.Path) == null; }).ToList();
    }

    static List<Part> From(Manifest m, List<Item> files) { return m.Packs.Where(p => p.Files.Any(files.Contains)).ToList(); }

    // Почему выбор v сейчас не применить (null — можно) и сколько качать
    public static string Check(string g, Manifest m, ICollection<string> v, out long load)
    {
        load = 0;
        if (v.Count == 0) return "Нужна хотя бы одна озвучка.";
        var miss = m == null ? new List<Item>() : Missing(g, m, v);
        if (m == null && v.Except(Have(g)).Any()) return "Эту озвучку нужно скачать, а связи с сервером нет. Проверьте интернет.";
        if (miss.Count == 0) return null;
        if (m.Mod.ToString() != Engine.Installed(g)) return "Сначала обновите мод: озвучка должна быть от той же сборки.";
        var packs = From(m, miss);
        load = Updater.ToLoad(packs);
        return Engine.Room(g, load, packs.Sum(p => p.Bytes));
    }

    // Сначала недостающее целиком на диск, потом на место, и только затем убрать снятое
    public static void Apply(Engine eng, string g, Manifest m, List<string> v, Action<int, string> progress)
    {
        if (!Engine.IsInstalled(g) || Updater.Find(g, "Data\\modvdf\\A2_Main.mod") == null) throw new SetupError("В этой папке сборка не установлена.");
        long load;
        string no = Check(g, m, v, out load);
        if (no != null) throw new SetupError(no);
        if (!Engine.CanWrite(g)) throw new SetupError("Нет прав на запись в папку игры.");
        Engine.EnsureNotRunning(g);
        progress(0, "Подготовка...");
        Func<bool> cancel = () => eng.Cancel;
        var files = m == null ? new List<Item>() : Missing(g, m, v);
        if (files.Count > 0)
        {
            eng.Fit(m);
            var packs = From(m, files);
            var arcs = Updater.Fetch(packs, progress, cancel);
            string own = Path.Combine(Engine.OwnDir(g), Engine.Tmp), tmp = Path.Combine(own, "voice");
            var put = new List<string>();
            try
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true); // остаток прерванной попытки
                Directory.CreateDirectory(tmp);
                for (int i = 0; i < arcs.Count; i++)
                {
                    string say = "Распаковка озвучки, архив " + (i + 1) + " из " + arcs.Count + "...";
                    Engine.Extract(Path.Combine(Engine.ExeDir, "bin\\7z.exe"), arcs[i], tmp, (p, s) => progress(p, say), cancel);
                }
                progress(99, "Проверяю озвучку...");
                foreach (var f in files)
                    if (!Updater.Same(Path.Combine(tmp, f.Path), f.Size, f.Sha, cancel)) throw new SetupError("Контрольная сумма не сошлась: " + f.Path + ". Мод не тронут.");
                Engine.EnsureNotRunning(g); // пока качали, игру могли запустить, а тома — переехать
                string dir = Path.GetDirectoryName(Updater.Find(g, "Data\\modvdf\\A2_Main.mod"));
                foreach (var f in files.OrderBy(x => x.Path)) // Data раньше System: пункт появляется, когда тома уже на месте
                {
                    string to = f.Path.StartsWith("Data\\") ? Path.Combine(dir, Path.GetFileName(f.Path)) : Path.Combine(g, f.Path);
                    Vdf.Move(Path.Combine(tmp, f.Path), to);
                    put.Add(to);
                }
            }
            catch
            {
                foreach (string f in put) try { Engine.Del(f); } catch (Exception) { }
                throw;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                    if (Directory.Exists(own) && Directory.GetFileSystemEntries(own).Length == 0) Directory.Delete(own);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        eng.Drop(g, v);
        Updater.Clean();
        progress(100, "Готово.");
    }
}
