using System.Security.Cryptography;

namespace OfflineAP;

/// <summary>Sabit varsayılan şifre yok: şifre boşsa ilk açılışta (ve başlatmadan önce) kullanıcıya seçtirilir.</summary>
public sealed partial class MainForm
{
    /// <summary>Şifre penceresini gösterir; geçerli bir şifre kaydedilirse true.</summary>
    private bool AskForPassword(bool firstRun)
    {
        using var dlg = new Form
        {
            Text = L.S("Wi-Fi şifresi", "Wi-Fi password"),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(460, 190), Font = Theme.Body,
            BackColor = Theme.Card, ShowInTaskbar = false,
        };
        var info = new Label
        {
            Location = new Point(16, 14), Size = new Size(428, 54), ForeColor = Theme.Text,
            Text = firstRun
                ? L.S("Erişim noktası için bir şifre belirleyin (8–63 karakter). Cihazlar bu şifreyle bağlanır; sonra \"Ağ\" kartından değiştirebilirsiniz.",
                      "Choose a password for the access point (8–63 characters). Devices connect with it; you can change it later in the \"Network\" card.")
                : L.S("Yayını başlatmak için bir Wi-Fi şifresi gerekli (8–63 karakter).",
                      "A Wi-Fi password is required to start broadcasting (8–63 characters)."),
        };
        var box = new TextBox { Location = new Point(16, 76), Width = 300, UseSystemPasswordChar = false, Font = new Font("Consolas", 10.5f) };
        var gen = new Button { Location = new Point(326, 74), Size = new Size(118, 28), Text = L.S("Rastgele üret", "Generate") };
        var err = new Label { Location = new Point(16, 108), Size = new Size(428, 22), ForeColor = Theme.RedFg };
        var ok = new Button { Text = L.S("Kaydet", "Save"), Location = new Point(250, 144), Size = new Size(94, 30), DialogResult = DialogResult.None };
        var cancel = new Button { Text = L.S("Sonra", "Later"), Location = new Point(350, 144), Size = new Size(94, 30), DialogResult = DialogResult.Cancel };
        gen.Click += (_, _) => { box.Text = RandomPassword(); err.Text = ""; };
        box.TextChanged += (_, _) => err.Text = "";
        ok.Click += (_, _) =>
        {
            string k = box.Text;
            if (k.Length is < 8 or > 63) { err.Text = L.S("Şifre 8–63 karakter olmalı.", "Password must be 8–63 characters."); return; }
            if (k.Contains('"')) { err.Text = L.S("Şifre tırnak (\") içermemeli.", "Password must not contain quotes (\")."); return; }
            dlg.DialogResult = DialogResult.OK;
        };
        dlg.Controls.AddRange(new Control[] { info, box, gen, err, ok, cancel });
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        box.Text = RandomPassword();
        box.SelectAll();

        if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        _txtKey.Text = box.Text;
        SaveSettings();
        AppendLog(L.S("Wi-Fi şifresi belirlendi.", "Wi-Fi password set."));
        return true;
    }

    /// <summary>Okunması kolay 12 karakterlik rastgele şifre (karışan 0/O, 1/l/I harfleri yok).</summary>
    private static string RandomPassword()
    {
        const string chars = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 12).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }
}
