using System.IO;
using AC_Controller.Services;

namespace AC_Controller.Tests;

public sealed class LocalFilesTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ac-controller-files-");

    [Fact]
    public void PathsMatchTheActiveFiles()
    {
        Assert.Equal(ConfigService.SettingsPath, LocalFiles.GetPath(LocalFile.Settings));
        Assert.Equal(Path.Combine(ConfigService.DataDirectory, "ac-controller.log"), LocalFiles.GetPath(LocalFile.Log));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalFiles.GetPath((LocalFile)99));
    }

    [Fact]
    public void FirstLogOpensEmptyAndLaterEntriesArePreserved()
    {
        var folder = Path.Combine(_directory.FullName, "dados locais");
        var path = DiagnosticLog.GetPath(folder);
        var editor = LocalFiles.PrepareEditor(LocalFile.Log, path);
        Assert.Equal(path, Assert.Single(editor.ArgumentList));
        Assert.Empty(File.ReadAllText(path));

        DiagnosticLog.Write(folder, "teste", new IOException("falha"));
        var original = File.ReadAllText(path);
        Assert.Contains("falha", original);
        LocalFiles.PrepareEditor(LocalFile.Log, path);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void SettingsOpenAsTextWithoutCreatingOrRewritingTheFile()
    {
        var path = Path.Combine(_directory.FullName, "settings.json");
        Assert.Throws<FileNotFoundException>(() => LocalFiles.PrepareEditor(LocalFile.Settings, path));
        Assert.False(File.Exists(path));

        File.WriteAllText(path, "{");
        var editor = LocalFiles.PrepareEditor(LocalFile.Settings, path);
        Assert.False(editor.UseShellExecute);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "notepad.exe"), editor.FileName);
        Assert.Equal(path, Assert.Single(editor.ArgumentList));
        Assert.Equal("{", File.ReadAllText(path));
    }

    public void Dispose() => _directory.Delete(true);
}
