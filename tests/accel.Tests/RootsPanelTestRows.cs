namespace Accel.Tests;

using System.Collections.Generic;
using System.Linq;
using Accel.App.ViewModels;

/// <summary>Panel A arranges roots by parent folder, so a root is not necessarily a top-level row.</summary>
internal static class RootsPanelTestRows
{
    public static IEnumerable<RootsPanelNodeViewModel> AllRows(this RootsPanelViewModel vm) => Below(vm.Roots);

    public static RootsPanelNodeViewModel RootRow(this RootsPanelViewModel vm, string path) =>
        vm.AllRows().Single(r => r.Kind == RootsPanelNodeKind.Root && r.Key == path);

    private static IEnumerable<RootsPanelNodeViewModel> Below(IEnumerable<RootsPanelNodeViewModel> rows) =>
        rows.SelectMany(r => new[] { r }.Concat(Below(r.Children)));
}
