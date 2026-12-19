namespace OfflineAP;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); // netsh OEM kod sayfası
        MainForm.AutoStart = args.Contains("--baslat", StringComparer.OrdinalIgnoreCase);
        // --onizleme <png>: örnek verili arayüzü çizip PNG'ye kaydeder ve çıkar (yayın/sürücü/güvenlik duvarına dokunmaz).
        int pi = Array.FindIndex(args, a => a.Equals("--onizleme", StringComparison.OrdinalIgnoreCase));
        if (pi >= 0 && pi + 1 < args.Length) MainForm.PreviewPath = args[pi + 1];
        // Dil: --dil tr|en (önizleme için) ya da ayar dosyası; ikisi de yoksa Windows'un arayüz dili.
        int di = Array.FindIndex(args, a => a.Equals("--dil", StringComparison.OrdinalIgnoreCase));
        L.Init(di >= 0 && di + 1 < args.Length ? args[di + 1].ToLowerInvariant() : AppSettings.Load().Language);
        MainForm.PreviewSwitchLanguage = args.Contains("--dil-degistir", StringComparer.OrdinalIgnoreCase);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
