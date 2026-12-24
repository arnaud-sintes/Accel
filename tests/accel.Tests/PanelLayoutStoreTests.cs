using Accel.App.Services;
using Xunit;

namespace Accel.Tests;

public sealed class PanelLayoutStoreTests
{
    [Fact]
    public void TheCollapsedPanelsAreRemembered_AndADamagedFileOpensBoth()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"accel-layout-{Guid.NewGuid():N}");
        string path = Path.Combine(dir, "accel-layout.json");
        try
        {
            var store = new PanelLayoutStore(path);
            Assert.Equal(new PanelLayout(), store.Load());

            store.Save(new PanelLayout(FilesCollapsed: true));
            Assert.Equal(new PanelLayout(FilesCollapsed: true), new PanelLayoutStore(path).Load());

            File.WriteAllText(path, "{oops");
            Assert.Equal(new PanelLayout(), store.Load());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
