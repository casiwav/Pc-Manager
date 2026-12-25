namespace Fosheptic.Scanner.UI;

/// <summary>
/// Turkish names for what the cleaning tools find. The services keep their English names, because the list of
/// protected caches is matched against them. A name that is not listed here, such as a program's, is shown as it is.
/// </summary>
internal static class CleanNames
{
    private static readonly Dictionary<string, string> Turkish = new(StringComparer.Ordinal)
    {
        // Groups
        ["GPU Shader Cache"] = "Ekran kartı gölgelendirici önbelleği",
        ["Crash & Error Reports"] = "Çökme ve hata raporları",
        ["Delivery Optimization"] = "Teslim İyileştirme",
        ["Windows Update"] = "Windows Update",
        ["Browser Cache"] = "Tarayıcı önbelleği",
        ["Browser Code Cache"] = "Tarayıcı kod önbelleği",
        ["Browser GPU Cache"] = "Tarayıcı grafik önbelleği",
        ["Windows Cache"] = "Windows önbelleği",
        ["App Cache"] = "Uygulama önbelleği",
        ["IDE Cache"] = "Kod düzenleyici önbelleği",
        ["Developer Cache"] = "Geliştirici önbelleği",

        // Windows repair page
        ["NVIDIA DirectX Shader Cache"] = "NVIDIA DirectX gölgelendirici önbelleği",
        ["NVIDIA OpenGL Shader Cache"] = "NVIDIA OpenGL gölgelendirici önbelleği",
        ["NVIDIA NV_Cache (Local)"] = "NVIDIA NV_Cache (kullanıcı)",
        ["NVIDIA NV_Cache (ProgramData)"] = "NVIDIA NV_Cache (ortak)",
        ["AMD DirectX Shader Cache"] = "AMD DirectX gölgelendirici önbelleği",
        ["AMD DXC Shader Cache"] = "AMD DXC gölgelendirici önbelleği",
        ["AMD OpenGL Shader Cache"] = "AMD OpenGL gölgelendirici önbelleği",
        ["AMD Vulkan Shader Cache"] = "AMD Vulkan gölgelendirici önbelleği",
        ["Intel Shader Cache"] = "Intel gölgelendirici önbelleği",
        ["Intel Shader Cache (LocalLow)"] = "Intel gölgelendirici önbelleği (LocalLow)",
        ["DirectX D3DSCache"] = "DirectX gölgelendirici önbelleği (D3DSCache)",
        ["Windows Error Reporting (User Archive)"] = "Windows hata raporları (kullanıcı, gönderilmiş)",
        ["Windows Error Reporting (User Queue)"] = "Windows hata raporları (kullanıcı, bekleyen)",
        ["Windows Error Reporting (System Archive)"] = "Windows hata raporları (sistem, gönderilmiş)",
        ["Windows Error Reporting (System Queue)"] = "Windows hata raporları (sistem, bekleyen)",
        ["Delivery Optimization Cache (ProgramData)"] = "Teslim İyileştirme önbelleği (ortak)",
        ["Delivery Optimization Cache (Windows)"] = "Teslim İyileştirme önbelleği (Windows)",
        ["Windows Update Download Cache"] = "Windows Update indirmeleri",
        ["Windows Kernel Minidumps"] = "Mavi ekran kayıtları (minidump)",

        // Update remnants
        ["Previous Windows Installation (Windows.old)"] = "Önceki Windows kurulumu (Windows.old)",
        ["Windows Upgrade Temporary Files ($WINDOWS.~BT)"] = "Windows yükseltme geçici dosyaları ($WINDOWS.~BT)",
        ["Windows Setup Temporary Files ($WINDOWS.~WS)"] = "Windows kurulum geçici dosyaları ($WINDOWS.~WS)",
        ["Windows Delivery Optimization Cache"] = "Teslim İyileştirme önbelleği",
        ["Windows CBS Component Logs"] = "Windows bileşen günlükleri (CBS)",
        ["Windows System Temp"] = "Windows geçici dosyaları",

        // Performance page
        ["User Temporary Files (%TEMP%)"] = "Kullanıcı geçici dosyaları (%TEMP%)",
        ["Removes unlocked temporary installer and application files in your %TEMP% directory."] = "Kurulumların ve programların %TEMP% klasöründe bıraktığı, kullanılmayan dosyaları siler.",
        ["Windows Temp"] = "Windows geçici dosyaları",
        ["Removes stale system-level temporary files in C:\\Windows\\Temp (requires elevation for some files)."] = "C:\\Windows\\Temp içindeki eski geçici dosyaları siler.",
        ["DirectX Shader Cache (D3DSCache)"] = "DirectX gölgelendirici önbelleği (D3DSCache)",
        ["Removes compiled Direct3D shader caches; Windows rebuilds needed shaders automatically."] = "Derlenmiş Direct3D gölgelendiricilerini siler; Windows gerekenleri yeniden oluşturur.",
        ["NVIDIA DXCache"] = "NVIDIA gölgelendirici önbelleği",
        ["Removes NVIDIA DirectX shader cache files stored under %LocalAppData%\\NVIDIA\\DXCache."] = "NVIDIA sürücüsünün DirectX gölgelendirici önbelleğini siler.",
        ["AMD DxCache"] = "AMD gölgelendirici önbelleği",
        ["Removes AMD DirectX shader cache files stored under %LocalAppData%\\AMD\\DxCache."] = "AMD sürücüsünün DirectX gölgelendirici önbelleğini siler.",
        ["Intel ShaderCache"] = "Intel gölgelendirici önbelleği",
        ["Removes Intel graphics shader cache files stored under %LocalAppData%\\Intel\\ShaderCache."] = "Intel sürücüsünün gölgelendirici önbelleğini siler.",
        ["User Crash Dumps"] = "Program çökme kayıtları",
        ["Removes user-mode application crash .dmp files stored under %LocalAppData%\\CrashDumps."] = "Çöken programların bıraktığı .dmp dosyalarını siler.",
    };

    internal static string Show(string text) => UiText.IsTurkish && Turkish.TryGetValue(text, out var name) ? name : text;

    internal static bool Knows(string text) => Turkish.ContainsKey(text);
}
