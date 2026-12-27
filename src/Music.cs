// Музыка окна через MCI: первой всегда тема меню мода (bin\menu.mp3), за ней menu_*.mp3 вперемешку, без повторов, и снова с темы.
// menu_*.mp3 лежат внутри Setup.exe: самообновление меняет только его, не bin. MCI играет лишь файлы - на время работы они в %TEMP%.
// Свои menu_*.mp3 можно положить и в bin. Нет файла или звука - просто тихо
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

static class Music
{
    static string Bin { get { return Path.Combine(Engine.ExeDir, "bin"); } }
    static string Temp { get { return Path.Combine(Path.GetTempPath(), "Archolos2_RU_music"); } }
    static string Theme { get { return Path.Combine(Bin, "menu.mp3"); } }
    static string Flag { get { return Path.Combine(Engine.ExeDir, "nomusic.txt"); } }
    public static bool Available { get { return File.Exists(Theme); } }
    public static bool On { get; private set; }
    static readonly Queue<string> next = new Queue<string>();
    static readonly System.Windows.Forms.Timer timer = Watch();

    [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int mciSendString(string cmd, StringBuilder ret, int size, IntPtr cb);
    static bool Do(string c) { return mciSendString(c, null, 0, IntPtr.Zero) == 0; }

    static System.Windows.Forms.Timer Watch()
    {
        var t = new System.Windows.Forms.Timer { Interval = 300 };
        t.Tick += delegate
        {
            var s = new StringBuilder(64);
            if (mciSendString("status a2 mode", s, s.Capacity, IntPtr.Zero) == 0 && s.ToString() == "stopped") Next();
        };
        return t;
    }

    public static void Start()
    {
        if (!File.Exists(Flag)) Play();
    }
    static void Play() { next.Clear(); Next(); }

    // Следующий трек; не открылся - пробуем дальше, но не больше одного круга
    static void Next()
    {
        Do("close a2"); On = false;
        for (int left = -1; left != 0 && !On; left--)
        {
            if (next.Count == 0) Fill();
            if (left < 0) left = next.Count + 1;
            string f = next.Dequeue();
            // menu_*.mp3 записаны на 2,9 дБ тише темы (tools\music\music.py) - играем их настолько же громче
            On = Do("open \"" + f + "\" type mpegvideo alias a2") && Do("setaudio a2 volume to " + (f == Theme ? 350 : 490)) && Do("play a2");
            if (!On) Do("close a2");
        }
        timer.Enabled = On;
    }
    static void Fill()
    {
        next.Enqueue(Theme);
        var l = Unpack();
        try { l.AddRange(Directory.GetFiles(Bin, "menu_*.mp3").Where(x => !l.Any(y => Path.GetFileName(y).Equals(Path.GetFileName(x), StringComparison.OrdinalIgnoreCase)))); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        var r = new Random();
        foreach (string f in l.OrderBy(x => r.Next())) next.Enqueue(f);
    }

    // Вложенные треки - в %TEMP%; уже лежат целиком (второе окно, прошлый запуск) - берём как есть
    static List<string> Unpack()
    {
        var l = new List<string>();
        var a = Assembly.GetExecutingAssembly();
        foreach (string n in a.GetManifestResourceNames().Where(x => x.StartsWith("menu_")))
            try
            {
                string f = Path.Combine(Temp, n);
                using (var s = a.GetManifestResourceStream(n))
                    if (!File.Exists(f) || new FileInfo(f).Length != s.Length)
                    {
                        Directory.CreateDirectory(Temp);
                        using (var o = File.Create(f)) s.CopyTo(o);
                    }
                l.Add(f);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        return l;
    }

    // Окно закрыто: временные треки больше не нужны
    public static void Close()
    {
        Stop();
        try { if (Directory.Exists(Temp)) Directory.Delete(Temp, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Stop() { timer.Stop(); Do("close a2"); On = false; }
    public static void Toggle()
    {
        if (On) Stop(); else Play();
        try { if (On) Engine.Del(Flag); else File.WriteAllText(Flag, ""); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
