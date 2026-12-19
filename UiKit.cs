using System.Drawing.Drawing2D;

namespace OfflineAP;

/// <summary>Kart düzeni (B) için renkler ve küçük denetimler.</summary>
public static class Theme
{
    public static readonly Color Page = Color.FromArgb(243, 243, 245);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(222, 222, 226);
    public static readonly Color Text = Color.FromArgb(28, 28, 30);
    public static readonly Color Muted = Color.FromArgb(108, 108, 114);
    public static readonly Color Accent = Color.FromArgb(0, 103, 192);
    public static readonly Color GreenBg = Color.FromArgb(223, 243, 230), GreenFg = Color.FromArgb(16, 112, 56);
    public static readonly Color RedBg = Color.FromArgb(252, 228, 228), RedFg = Color.FromArgb(168, 32, 32);
    public static readonly Color AmberBg = Color.FromArgb(253, 241, 214), AmberFg = Color.FromArgb(133, 79, 11);
    public static readonly Color GrayBg = Color.FromArgb(236, 236, 238), GrayFg = Color.FromArgb(88, 88, 94);
    public static readonly Font Body = new("Segoe UI", 9.75f);
    public static readonly Font Small = new("Segoe UI", 8.75f);
    public static readonly Font Title = new("Segoe UI Semibold", 11f);
    public static readonly Font Big = new("Segoe UI Semibold", 13f);

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void DoubleBuffer(Control c) =>
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(c, true);
}

/// <summary>Aç/kapa anahtarı: CheckBox'tan türer (Checked/CheckedChanged aynen çalışır), kendi çizer.</summary>
public sealed class ToggleSwitch : CheckBox
{
    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Height = 26;
        Font = Theme.Body;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 2, 0, 2);
    }

    public override Size GetPreferredSize(Size proposed)
    {
        var t = TextRenderer.MeasureText(Text, Font);
        return new Size(46 + t.Width + 4, Math.Max(26, t.Height + 6));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(1, (Height - 18) / 2f, 34, 18);
        Color on = Enabled ? Theme.Accent : Color.FromArgb(160, 180, 200);
        Color off = Enabled ? Color.FromArgb(190, 190, 196) : Color.FromArgb(220, 220, 224);
        using (var b = new SolidBrush(Checked ? on : off))
        using (var path = Theme.Round(track, 9))
            g.FillPath(b, path);
        float kx = Checked ? track.Right - 16 : track.X + 2;
        using (var kb = new SolidBrush(Color.White))
            g.FillEllipse(kb, kx, track.Y + 2, 14, 14);
        var tr = new Rectangle(44, 0, Width - 44, Height);
        TextRenderer.DrawText(g, Text, Font, tr, Enabled ? Theme.Text : Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, new Rectangle(42, 3, Math.Min(Width - 44, TextRenderer.MeasureText(Text, Font).Width + 4), Height - 6));
    }
}

/// <summary>Beyaz, ince kenarlı, başlıklı kart.</summary>
public sealed class Card : Panel
{
    private string _title;

    /// <summary>Kart başlığı (dil değişince yeniden atanır).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Title { get => _title; set { _title = value; Invalidate(); } }

    public Card(string title)
    {
        _title = title;
        BackColor = Theme.Card;
        Padding = new Padding(14, string.IsNullOrEmpty(title) ? 10 : 38, 14, 12);
        Margin = new Padding(6);
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? Subtitle { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using var pen = new Pen(Theme.Border);
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        if (!string.IsNullOrEmpty(_title))
        {
            TextRenderer.DrawText(g, _title, Theme.Title, new Point(12, 10), Theme.Text);
            if (!string.IsNullOrEmpty(Subtitle))
            {
                int w = TextRenderer.MeasureText(_title, Theme.Title).Width;
                TextRenderer.DrawText(g, Subtitle, Theme.Small, new Rectangle(12 + w + 6, 10, Width - w - 30, 22), Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }
}

/// <summary>Renkli yuvarlak köşeli etiket (durum rozeti).</summary>
public sealed class Pill : Label
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color Fill { get; set; } = Theme.GrayBg;
    public Pill()
    {
        AutoSize = false;
        Font = new Font("Segoe UI Semibold", 9.5f);
        TextAlign = ContentAlignment.MiddleCenter;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 26;
    }

    public void Set(string text, Color bg, Color fg)
    {
        Text = text; Fill = bg; ForeColor = fg;
        Width = TextRenderer.MeasureText(text, Font).Width + 26;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(Fill);
        using var p = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f);
        g.FillPath(b, p);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
