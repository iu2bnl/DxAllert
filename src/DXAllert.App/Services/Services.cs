using System.IO;
using System.Media;
using DXAllert.Core;
using Microsoft.Toolkit.Uwp.Notifications;
using Microsoft.Win32;

namespace DXAllert.App.Services;

/// <summary>
/// Cifratura della password di QRZ con la protezione dati di Windows (DPAPI): il valore salvato
/// si può decifrare solo dallo stesso utente Windows su questo computer.
/// </summary>
public static class Secret
{
    public static string Protect(string plain) =>
        plain.Length == 0 ? "" : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
            System.Text.Encoding.UTF8.GetBytes(plain), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));

    public static string Unprotect(string stored)
    {
        if (stored.Length == 0) return "";
        try
        {
            return System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(
                Convert.FromBase64String(stored), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
        }
        catch (Exception ex)
        {
            Log.Warn($"Password QRZ salvata non leggibile ({ex.GetType().Name}): va reinserita nelle impostazioni");
            return "";
        }
    }
}

/// <summary>Avvio con Windows: stessa voce di registro scritta dall'installer.</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DXAllert";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        if (enabled == IsEnabled()) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
        else key.DeleteValue(ValueName, false);
    }
}

/// <summary>Notifiche toast di Windows e suono.</summary>
public static class Notifier
{
    public static void Show(Alert alert, bool sound, int soundKind = 0, string soundFile = "")
    {
        Log.Info($"Avviso: {alert.Title} | {alert.Text.Replace('\n', ' ')}");
        try
        {
            var toast = new ToastContentBuilder()
                .AddText(alert.Title)
                .AddText(alert.Text)
                .AddAttributionText("DXAllert");
            // Il suono lo gestiamo noi, così l'opzione "suono" vale sempre.
            toast.AddAudio(new ToastAudio { Silent = true });
            toast.Show();
        }
        catch (Exception ex) { Log.Error("Notifica toast non riuscita", ex); }
        if (sound) AlertSounds.Play(soundKind, soundFile);
    }
}

/// <summary>Suoni dell'avviso ON AIR. I toni sono generati dal programma (WAV in memoria), senza file esterni.</summary>
public static class AlertSounds
{
    public static readonly string[] Names = { "«DX» in telegrafia", "Tre toni in salita", "Suono di Windows", "File WAV a scelta…" };

    private static readonly Lazy<byte[]> Morse = new(() => MorseWav("-.. -..-", tone: 750, wpm: 22));
    private static readonly Lazy<byte[]> Chime = new(() => Tones((660, 120), (0, 40), (880, 120), (0, 40), (1175, 260)));
    private static SoundPlayer? _player;   // tenuto vivo finché suona

    public static void Play(int kind, string file)
    {
        try
        {
            switch (kind)
            {
                case 1: PlayBytes(Chime.Value); break;
                case 2: SystemSounds.Exclamation.Play(); break;
                case 3 when File.Exists(file):
                    _player = new SoundPlayer(file);
                    _player.Play();
                    break;
                default: PlayBytes(Morse.Value); break;
            }
        }
        catch (Exception ex) { Log.Warn($"Suono dell'avviso: {ex.Message}"); }
    }

    private static void PlayBytes(byte[] wav)
    {
        _player = new SoundPlayer(new MemoryStream(wav));
        _player.Play();
    }

    /// <summary>Codice Morse ("-.. -..-") a una data velocità: punto = 1 unità, linea = 3, pausa tra lettere = 3.</summary>
    public static byte[] MorseWav(string code, int tone, int wpm)
    {
        var unit = 1200 / wpm;   // millisecondi per unità (PARIS)
        var parts = new List<(int Hz, int Ms)>();
        foreach (var c in code)
        {
            if (c == ' ') { parts.Add((0, unit * 2)); continue; }   // con la pausa dopo il segno fa 3 unità
            parts.Add((tone, c == '-' ? unit * 3 : unit));
            parts.Add((0, unit));
        }
        return Tones(parts.ToArray());
    }

    /// <summary>WAV mono 16 bit 22050 Hz con i toni dati (Hz 0 = silenzio), con brevi rampe per non avere click.</summary>
    public static byte[] Tones(params (int Hz, int Ms)[] parts)
    {
        const int rate = 22050;
        var samples = new List<short>();
        foreach (var (hz, ms) in parts)
        {
            var n = rate * ms / 1000;
            var ramp = Math.Min(n / 4, rate * 4 / 1000);
            for (var i = 0; i < n; i++)
            {
                if (hz == 0) { samples.Add(0); continue; }
                var env = Math.Min(1.0, Math.Min(i, n - 1 - i) / (double)Math.Max(1, ramp));
                samples.Add((short)(Math.Sin(2 * Math.PI * hz * i / rate) * env * 0.55 * short.MaxValue));
            }
        }
        using var ms2 = new MemoryStream();
        using var w = new BinaryWriter(ms2);
        var data = samples.Count * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + data); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(data);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return ms2.ToArray();
    }
}
