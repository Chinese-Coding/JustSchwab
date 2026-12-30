namespace JustSchwab.Tests;

internal sealed class TempLedger : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("justschwab");

    public string FileName => Path.Combine(_folder.FullName, "ledger.sqlite");

    public void Dispose()
    {
        _folder.Delete(true);
    }
}
