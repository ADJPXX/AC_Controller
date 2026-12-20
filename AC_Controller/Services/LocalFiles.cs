using System.Diagnostics;
using System.IO;

namespace AC_Controller.Services;

internal enum LocalFile { Settings, Log }

internal static class LocalFiles
{
    public static string GetPath(LocalFile file) => file switch
    {
        LocalFile.Settings => ConfigService.SettingsPath,
        LocalFile.Log => DiagnosticLog.GetPath(ConfigService.DataDirectory),
        _ => throw new ArgumentOutOfRangeException(nameof(file))
    };

    public static void Open(LocalFile file)
    {
        using var editor = Process.Start(PrepareEditor(file, GetPath(file)))
            ?? throw new InvalidOperationException("Não foi possível iniciar o Bloco de Notas.");
    }

    internal static ProcessStartInfo PrepareEditor(LocalFile file, string path)
    {
        if (!File.Exists(path))
        {
            if (file != LocalFile.Log)
                throw new FileNotFoundException("O arquivo de configuração não foi encontrado.", path);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var log = File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        }

        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
        {
            UseShellExecute = false,
            ArgumentList = { path }
        };
    }
}
