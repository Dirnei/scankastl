using Microsoft.Data.Sqlite;

namespace Scankastl.Tests;

public sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("scankastl-").FullName;

    public string this[string name] => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // Pooled connections keep database files open.
        Directory.Delete(Path, recursive: true);
    }
}
