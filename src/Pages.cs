// Окна установщика: Ui — цвета и кнопки, Page — страница внутри главного окна, FirstPage — что делать с первой сборкой, VoicePage — озвучка, GraphicsPage и AddonsPage — выбор рендера и плагинов.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

static class Ui
{
    public static readonly Color Back = Color.FromArgb(24, 19, 19), Edge = Color.FromArgb(64, 52, 50), Ink = Color.FromArgb(238, 230, 220), Dim = Color.FromArgb(172, 160, 150),
        Accent = Color.FromArgb(232, 120, 98), Soft = Color.FromArgb(52, 40, 38), Good = Color.FromArgb(160, 214, 140), Bad = Color.FromArgb(255, 138, 118), Warn = Color.FromArgb(240, 200, 110);
    public const int W = 1120, H = 680; // размер окна при масштабе 100 %

    public static Button Plain(Button b) { return Paint(b, Color.FromArgb(46, 38, 38), Color.FromArgb(110, 92, 84)); }
    public static Button Main(Button b) { return Paint(b, Color.FromArgb(146, 40, 32), Color.FromArgb(196, 84, 66)); }
    // Редкое действие: текст без рамки, под мышью светлее
    public static Button Link(Button b)
    {
        Paint(b, Color.Transparent, Color.Black);
        b.FlatAppearance.BorderSize = 0; b.ForeColor = Dim;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(46, 38, 38); b.FlatAppearance.MouseDownBackColor = Color.FromArgb(34, 28, 28);
        return b;
    }
    static Button Paint(Button b, Color back, Color edge)
    {
        b.FlatAppearance.BorderSize = 1;
        b.FlatStyle = FlatStyle.Flat; b.BackColor = back; b.ForeColor = Ink; b.UseVisualStyleBackColor = false;
        b.FlatAppearance.BorderColor = edge; b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.25f); b.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(back, 0.05f);
        return b;
    }
    // Масштаб Windows: раскладка задана для 100 %. Встроенный AutoScale часть полей растягивал дважды, поэтому считаем сами.
    // Окно выше экрана (1366x768, крупный масштаб) — уменьшаем всё вместе со шрифтами. MaxH — высота рабочей области, для снимков
    public static int MaxH;
    static float k, font;
    public static void Scale(Form f)
    {
        if (k == 0)
        {
            using (var g = f.CreateGraphics()) k = g.DpiX / 96f;
            int max = MaxH > 0 ? MaxH : Screen.FromPoint(Cursor.Position).WorkingArea.Height;
            float fit = (max - SystemInformation.CaptionHeight - 12) / (float)H;
            font = Math.Min(1f, fit / k); k = Math.Min(k, fit);
        }
        f.ClientSize = new Size((int)(f.ClientSize.Width * k), (int)(f.ClientSize.Height * k));
        Children(f);
        f.ResumeLayout(true);
    }
    static void Children(Control p)
    {
        foreach (Control c in p.Controls)
        {
            var a = c.Anchor; var r = c.Bounds;
            c.Anchor = AnchorStyles.None;
            if (font < 1f) c.Font = new Font(c.Font.FontFamily, c.Font.Size * font, c.Font.Style);
            c.Location = new Point((int)(r.X * k), (int)(r.Y * k));
            if (!c.AutoSize || c is TextBox || c.Text == "") c.Size = new Size((int)(r.Width * k), Math.Max(1, (int)(r.Height * k)));
            Children(c);
            c.Anchor = a;
        }
    }

    public static Label Text(string s, int x, int y, Color c, float size = 9.75f, bool bold = false)
    {
        return new Label { Text = s, Location = new Point(x, y), AutoSize = true, ForeColor = c, BackColor = Color.Transparent, Font = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size), UseMnemonic = false };
    }
}

// Страница: вложенная форма без рамки. Наследник строит раскладку для 100 % и в конце зовёт Ui.Scale
class Page : Form
{
    public Action<bool> Closing2; // true — принять, false — назад
    protected readonly Button back = Ui.Plain(new Button()), go = Ui.Main(new Button());

    protected Page(string title, string sub, string ok)
    {
        SuspendLayout();
        TopLevel = false; FormBorderStyle = FormBorderStyle.None; BackColor = Ui.Back; ForeColor = Ui.Ink; Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(Ui.W, Ui.H);
        Controls.Add(Ui.Text(title, 18, 12, Ui.Ink, 16f, true));
        Controls.Add(Ui.Text(sub, 20, 46, Ui.Dim));
        Controls.Add(new Panel { Bounds = new Rectangle(0, 624, Ui.W, 1), BackColor = Ui.Edge, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom });
        back.Text = "Назад"; back.SetBounds(860, 635, 110, 34); go.Text = ok; go.SetBounds(980, 635, 124, 34);
        back.Anchor = go.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        back.Click += delegate { End(false); }; go.Click += delegate { if (Confirm()) End(true); };
        Controls.AddRange(new Control[] { back, go });
    }
    protected virtual bool Confirm() { return true; }
    public Button Ok { get { return go; } }
    public Button Cancel { get { return back; } }
    void End(bool ok) { if (Closing2 != null) Closing2(ok); }

    public static void ShowShot(PictureBox pic, string file)
    {
        var was = pic.Image;
        pic.Image = null;
        if (was != null) was.Dispose();
        if (file == null) return;
        try { pic.Image = Image.FromStream(new MemoryStream(File.ReadAllBytes(file))); } // GIF PictureBox проигрывает сам
        catch (ArgumentException) { }
        catch (IOException) { }
    }
}

// Стоит первая сборка: разложить её файлы или скачать мод заново
class FirstPage : Page
{
    readonly RadioButton keep;
    public bool Keep { get { return keep.Checked; } }

    public FirstPage(long part, long whole, bool cur)
        : base("Здесь стоит первая сборка", "Сохранения, плагины и настройки останутся в обоих случаях.", "Далее")
    {
        keep = Row(96, "Использовать файлы, которые уже есть", string.Format("Скачать {0}. Файлы первой сборки разложатся по-новому прямо на диске, на это время нужно около 6 ГБ свободного места. Русская озвучка останется той же.", MainForm.Gb(part)), cur);
        Row(196, "Скачать мод заново", string.Format("Скачать {0}. Все файлы мода заменятся новыми. Русская озвучка в новой сборке сжата сильнее, поэтому места мод займёт меньше.", MainForm.Gb(whole)), !cur);
        Ui.Scale(this);
    }

    RadioButton Row(int y, string name, string note, bool on)
    {
        var b = new RadioButton { Text = name, Checked = on, Font = new Font("Segoe UI Semibold", 12f), Location = new Point(24, y), AutoSize = true, ForeColor = Ui.Ink, UseMnemonic = false };
        var n = new Label { Text = note, ForeColor = Ui.Dim, Bounds = new Rectangle(43, y + 30, 760, 44), UseMnemonic = false };
        n.Click += delegate { b.Checked = true; };
        Controls.AddRange(new Control[] { b, n });
        return b;
    }
}

// Озвучка. have — что стоит сейчас (null — мод только ставится); cost — итог для выбора: { текст, почему нельзя }
class VoicePage : Page
{
    readonly List<string> have;
    readonly Func<List<string>, string[]> cost;
    readonly CheckBox[] box = new CheckBox[2];
    readonly Label total = new Label();
    public List<string> Choice { get { return Voices.All.Where((x, i) => box[i].Checked).ToList(); } }

    public VoicePage(List<string> cur, List<string> have, string ok, Func<List<string>, string[]> cost)
        : base("Озвучка", have != null ? "Снятая галочка убирает озвучку с диска. Перед сменой закройте игру." : "Добавить или убрать озвучку можно и позже, этим же установщиком.", ok)
    {
        this.have = have; this.cost = cost;
        Row(0, 96, "Русская", "Старые реплики на русском. Новых реплик версии 2.0 (примерно каждая шестая) на русском нет, они на польском.", cur);
        Row(1, 176, "Польская", "Все реплики на польском, текст русский.", cur);
        Controls.Add(new Label { Text = "У каждой озвучки свои пункты в окне запуска: обычный и Hardcore. Сохранения у русской и польской общие, переключаться можно когда угодно; у Hardcore сохранения отдельные.", ForeColor = Ui.Dim, Bounds = new Rectangle(24, 262, 800, 44), UseMnemonic = false });
        total.SetBounds(20, 632, 820, 40); total.TextAlign = ContentAlignment.MiddleLeft; total.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        Controls.Add(total);
        Sum();
        Ui.Scale(this);
    }

    void Row(int i, int y, string name, string note, List<string> cur)
    {
        var b = box[i] = new CheckBox { Text = name + (have != null && have.Contains(Voices.All[i]) ? "  (стоит)" : ""), Checked = cur.Contains(Voices.All[i]), Font = new Font("Segoe UI Semibold", 12f), Location = new Point(24, y), AutoSize = true, ForeColor = Ui.Ink, UseMnemonic = false };
        b.CheckedChanged += delegate { Sum(); };
        var n = new Label { Text = note, ForeColor = Ui.Dim, Bounds = new Rectangle(43, y + 30, 760, 40), UseMnemonic = false };
        n.Click += delegate { b.Checked = !b.Checked; };
        Controls.AddRange(new Control[] { b, n });
    }

    void Sum()
    {
        if (box[0] == null || box[1] == null) return;
        var v = Choice;
        var r = cost(v);
        bool same = have != null && v.Count == have.Count && v.All(have.Contains);
        total.Text = r[1] ?? (r[0] != "" ? r[0] : same ? "Ничего не изменится." : "Скачивать ничего не нужно.");
        total.ForeColor = r[1] != null ? Ui.Bad : Ui.Ink;
        go.Enabled = r[1] == null && (!same || r[0] != "");
    }
}

// Чем рисовать игру. Плагины здесь не трогаются
class GraphicsPage : Page
{
    public Render Choice;
    readonly PictureBox pic = new PictureBox();
    readonly Label text = new Label();
    readonly LinkLabel link = new LinkLabel();
    readonly List<Addon> list;
    readonly Render was;

    public GraphicsPage(List<Addon> addons, Render cur, bool installed)
        : base("Графика", installed ? "Плагины и сохранения не изменятся. Перед сменой закройте игру." : "Выберите, чем рисовать игру. Поменять можно в любой момент, этим же установщиком.", installed ? "Применить" : "Далее")
    {
        list = addons; was = installed ? cur : null; Choice = cur;
        int y = 84; var all = Render.All(addons);
        int step = Math.Min(78, 536 / all.Count); // до 8 пунктов: с «своим рендером»
        foreach (var r in all)
        {
            var it = r;
            var b = new RadioButton { Text = r.Text + (installed && r.Same(cur) ? "  (сейчас)" : ""), Checked = r.Same(cur), Font = new Font("Segoe UI Semibold", 10.5f), Location = new Point(24, y), AutoSize = true, ForeColor = Ui.Ink, UseMnemonic = false };
            b.CheckedChanged += delegate { if (b.Checked) { Choice = it; Pick(); } };
            var n = new Label { Text = r.Note, ForeColor = Ui.Dim, Font = new Font("Segoe UI", 9f), Bounds = new Rectangle(43, y + 25, 380, Math.Min(40, step - 27)) };
            n.Click += delegate { b.Checked = true; };
            Controls.AddRange(new Control[] { b, n });
            y += step;
        }
        pic.SetBounds(448, 84, 656, 410); pic.SizeMode = PictureBoxSizeMode.Zoom; pic.BackColor = Color.FromArgb(14, 11, 11);
        pic.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        text.SetBounds(448, 506, 656, 84); text.ForeColor = Ui.Ink; text.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        link.SetBounds(446, 592, 400, 24); link.Text = "Страница проекта"; link.LinkColor = Ui.Accent; link.ActiveLinkColor = Ui.Ink; link.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        link.LinkClicked += delegate { try { System.Diagnostics.Process.Start((string)link.Tag); } catch (System.ComponentModel.Win32Exception) { } };
        Controls.AddRange(new Control[] { pic, text, link });
        Pick();
        Ui.Scale(this);
    }

    void Pick()
    {
        var a = list.FirstOrDefault(x => x.Id == Choice.Id);
        int i = Math.Max(0, Array.IndexOf(AddonSet.Apis, Choice.Api)); // GD3D11_1..3 — по режимам, как Apis
        ShowShot(pic, a != null && a.Shots.Count > 0 ? a.Shots[Math.Min(i, a.Shots.Count - 1)] : null);
        text.Text = a != null ? a.Text : Choice.Note;
        if (was != null && a != null && !Choice.Same(was)) text.Text += "\r\nНастройки рендера начнутся с исходных: у режимов они разные.";
        link.Visible = a != null && a.Url != null; link.Tag = a == null ? null : a.Url;
        go.Enabled = was == null || !Choice.Same(was) || (a != null && a.Old);
    }
}

class AddonsPage : Page
{
    readonly List<Addon> plugins;
    readonly Panel rows = new Panel();
    readonly PictureBox pic = new PictureBox();
    readonly Label name = new Label(), text = new Label(), none = new Label(), count = new Label(), total = new Label();
    readonly LinkLabel link = new LinkLabel();
    readonly Button prev = Ui.Plain(new Button()), next = Ui.Plain(new Button());
    readonly Dictionary<Addon, Panel> row = new Dictionary<Addon, Panel>();
    readonly CheckBox all = new CheckBox();
    readonly List<CheckBox> boxes = new List<CheckBox>();
    bool bulk;
    Addon cur;
    int shot;

    public AddonsPage(List<Addon> addons, bool installed)
        : base("Плагины", "Мод работает и без них. Добавить или убрать плагины можно и позже, этим же установщиком.", installed ? "Применить" : "Установить")
    {
        plugins = addons.Where(x => !Render.Is(x)).ToList();
        const AnchorStyles Bottom = AnchorStyles.Bottom, Left = AnchorStyles.Left, Right = AnchorStyles.Right, Top = AnchorStyles.Top;
        all.Text = "Выбрать все"; all.SetBounds(24, 74, 240, 26); all.AutoCheck = false; all.ForeColor = Ui.Ink;
        all.Click += delegate { bool v = !plugins.All(x => x.On); bulk = true; foreach (var b in boxes) b.Checked = v; bulk = false; Sum(); };
        Controls.Add(all);
        rows.SetBounds(12, 102, 388, 518); rows.AutoScroll = true; rows.Anchor = Top | Bottom | Left; // не влезло — появится прокрутка
        Controls.Add(rows);
        int y = 0; string grp = null;
        foreach (var a in plugins)
        {
            if (a.Group != grp) { rows.Controls.Add(Ui.Text(grp = a.Group, 8, y + 1, Ui.Accent, 9f, true)); y += 20; }
            var it = a;
            var p = new Panel { Bounds = new Rectangle(0, y, 366, 42), Cursor = Cursors.Hand };
            var c = new CheckBox { Checked = a.On, Location = new Point(12, 13), Size = new Size(18, 18) };
            var n = Ui.Text(a.Name, 36, 1, Ui.Ink, 9.75f, true);
            var t = Ui.Text(a.Foreign ? "Уже есть в игре, поставлено отдельно" : a.Old ? "В пакете другая версия - обновится" : a.Found != null ? "Похожий уже стоит: " + a.Found : a.Tag, 36, 21, a.Old ? Ui.Accent : a.Found != null ? Ui.Warn : Ui.Dim, 8.5f);
            boxes.Add(c);
            c.CheckedChanged += delegate { it.On = c.Checked; if (!bulk) { Sum(); Show(it, 0); } };
            foreach (Control x in new Control[] { p, n, t }) x.Click += delegate { Show(it, 0); };
            p.Controls.AddRange(new Control[] { c, n, t });
            rows.Controls.Add(p); row[a] = p;
            y += 43;
        }
        pic.SetBounds(412, 76, 692, 424); pic.SizeMode = PictureBoxSizeMode.Zoom; pic.BackColor = Color.FromArgb(14, 11, 11);
        none.SetBounds(412, 76, 692, 424); none.Text = "Скриншот готовится"; none.TextAlign = ContentAlignment.MiddleCenter; none.ForeColor = Ui.Dim; none.BackColor = Color.FromArgb(34, 28, 28);
        pic.Anchor = none.Anchor = Top | Bottom | Left | Right;
        prev.Text = "<"; next.Text = ">";
        prev.SetBounds(962, 507, 36, 30); next.SetBounds(1068, 507, 36, 30); count.SetBounds(998, 507, 70, 30); count.TextAlign = ContentAlignment.MiddleCenter; count.ForeColor = Ui.Dim;
        name.SetBounds(410, 507, 370, 30); name.Font = new Font("Segoe UI Semibold", 13f); name.UseMnemonic = false;
        text.SetBounds(412, 538, 692, 84); text.UseMnemonic = false;
        link.LinkColor = Ui.Accent; link.ActiveLinkColor = Ui.Ink; link.TextAlign = ContentAlignment.MiddleRight; link.SetBounds(784, 507, 168, 30);
        prev.Anchor = next.Anchor = count.Anchor = link.Anchor = Right | Bottom; name.Anchor = Left | Bottom; text.Anchor = Left | Right | Bottom;
        link.Text = "Тема на форуме";
        link.LinkClicked += delegate { try { System.Diagnostics.Process.Start(cur.Url); } catch (System.ComponentModel.Win32Exception) { } };
        prev.Click += delegate { Show(cur, shot - 1); }; next.Click += delegate { Show(cur, shot + 1); };
        total.SetBounds(20, 638, 820, 28); total.TextAlign = ContentAlignment.MiddleLeft; total.Anchor = Left | Bottom;
        Controls.AddRange(new Control[] { pic, none, prev, next, count, name, link, text, total });
        Sum();
        Show(plugins[0], 0);
        Ui.Scale(this);
    }

    // Снятая галочка убирает плагин: спросить, иначе «обновить один» легко превращается в «удалить остальные»
    protected override bool Confirm()
    {
        var off = plugins.Where(x => x.Installed && !x.On).Select(x => x.Name).ToArray();
        return off.Length == 0 || MessageBox.Show(this, "Без галочки - значит убрать из игры:\r\n\r\n" + string.Join(", ", off) + "\r\n\r\nУбрать? Настройки сохранятся. Если нет, верните галочки: стоящие плагины обновляются сами.", "Плагины", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    void Sum()
    {
        var on = plugins.Where(x => x.On).ToList();
        int off = plugins.Count(x => x.Installed && !x.On), upd = on.Count(x => x.Old), add = on.Count(x => !x.Installed);
        total.Text = string.Format("Выбрано: {0} из {1}, на диске {2} МБ", on.Count, plugins.Count, on.Sum(x => x.Mb))
            + (add > 0 ? ". Добавится: " + add : "") + (upd > 0 ? ". Обновится: " + upd : "") + (off > 0 ? ". Будет убрано: " + off : "");
        total.ForeColor = off > 0 ? Ui.Accent : Ui.Ink;
        all.Checked = on.Count == plugins.Count;
    }

    void Show(Addon a, int n)
    {
        foreach (var k in row) k.Value.BackColor = k.Key == a ? Ui.Soft : Ui.Back;
        cur = a;
        int c = a.Shots.Count;
        shot = c == 0 ? 0 : (n + c) % c;
        ShowShot(pic, c > 0 ? a.Shots[shot] : null);
        none.Visible = pic.Image == null; pic.Visible = !none.Visible;
        prev.Visible = next.Visible = c > 1;
        count.Text = c > 1 ? (shot + 1) + " из " + c : "";
        name.Text = a.Name; text.Text = a.Text + (a.Found != null ? "\r\nВ игре есть " + a.Found + ": " + a.RivalNote : "");
        link.Visible = a.Url != null && a.Url.StartsWith("https://");
    }
}
