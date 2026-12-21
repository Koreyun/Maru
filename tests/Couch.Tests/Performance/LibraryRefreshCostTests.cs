using System.Diagnostics;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Tests.Shell.Ui;
using Xunit.Abstractions;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Performance;

/// <summary>
/// P1's budget: the library keeping itself up to date must cost nothing on screen when nothing
/// changed. A background look at an unchanged library of 2,000 games, with the grid and Home open,
/// builds no tile and keeps the interface thread's share under a few milliseconds (the scan and
/// the read-back run off it). Without RefreshInBackgroundAsync's comparison, every look rebuilt
/// every page twice (refreshing started, refreshing ended): about 3 s of interface thread for the
/// grid alone (ShellBudgetTests' build time).
/// </summary>
[Collection(PerformanceCollection.Name)]
public sealed class LibraryRefreshCostTests(ITestOutputHelper output)
{
    [Fact]
    public void A_background_look_at_an_unchanged_library_builds_no_tile_and_barely_touches_the_interface_thread() => Headless.Run(() =>
    {
        var games = Enumerable.Range(1, 2000).Select(i => Steam(i.ToString("0000"), $"Game {i:0000}", lastPlayed: i <= 30 ? Now.AddHours(-i) : null)).ToArray();
        var state = State(_ => ScanOf(games), games);
        var ctx = new GamesContext { Library = state };
        using var ui = new ShellUi();
        var home = new HomePage(ctx);
        ui.Show(home);
        var grid = ui.Show(new GameGridPage(ctx, Couch.Library.Games.GameView.Default), Couch.Shell.Host.ShellRoutes.GameGrid);
        var gridTiles = grid.GetVisualDescendants().OfType<CouchTile>().ToList();
        var homeTiles = home.GetVisualDescendants().OfType<CouchTile>().ToList();
        int version = state.Version;

        Headless.Settle(); // whatever earlier work is still queued runs before the meter starts

        // The interface thread's own CPU time, not a stopwatch: a build or the other test classes
        // taking the processor away do not count (a stopwatch budget here failed once under a
        // full parallel run). The scan and the read-back run on other threads and are not counted;
        // the waits between the thread's turns sleep, and sleeping costs no CPU time.
        const int looks = 20;
        var cpu = ThreadCpu.Start();
        var wall = Stopwatch.StartNew();
        for (int i = 0; i < looks; i++)
        {
            var look = state.RefreshInBackgroundAsync();
            while (!look.IsCompleted)
            {
                Thread.Sleep(1);
                Dispatcher.UIThread.RunJobs();
            }
            Headless.Settle();
        }
        double perLook = cpu.Elapsed.TotalMilliseconds / looks;
        output.WriteLine($"background look at 2,000 unchanged games: {perLook:0.0} ms of interface-thread CPU per look (layout ticks included; {wall.Elapsed.TotalMilliseconds / looks:0} ms wall each), version {version} -> {state.Version}");

        Assert.Equal(version, state.Version);
        Assert.Equal(gridTiles, grid.GetVisualDescendants().OfType<CouchTile>().ToList()); // no tile built again
        Assert.Equal(homeTiles, home.GetVisualDescendants().OfType<CouchTile>().ToList());
        // Measured 2026-11-16 on the desk PC (headless Debug): about 1 ms per look. Budget 15 ms per look
        // (300 ms over the 20, many scheduler ticks above the counter's step); a rebuild of the
        // 2,000-tile grid alone costs seconds.
        Assert.True(perLook < 15, $"{perLook:0.0} ms of interface-thread CPU per look (budget 15)");
    });
}
