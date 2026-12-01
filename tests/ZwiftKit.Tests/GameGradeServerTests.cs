using System.Net.Sockets;
using System.Text;
using ZwiftKit.Gamepad;

namespace ZwiftKit.Tests;

public class GameGradeServerTests
{
    [Theory]
    [InlineData("grade 3.25", 3.25)]
    [InlineData("grade -7.5", -7.5)]
    [InlineData("  grade 0.00  ", 0.0)]
    [InlineData("grade 250", 100.0)] // clamped
    public void Parses_grade_lines_with_invariant_decimal_point(string line, double expected)
    {
        using var server = new GameGradeServer();
        double? got = null;
        server.GradeReceived += (_, g) => got = g;
        server.ProcessLine(line);
        Assert.Equal(expected, got);
    }

    [Theory]
    [InlineData("grade 3,25")]   // comma decimal (Danish locale) must not be accepted silently as 325
    [InlineData("grade abc")]
    [InlineData("grade NaN")]
    [InlineData("grade")]
    [InlineData("hello tmzwift-grade 1")]
    [InlineData("")]
    public void Ignores_invalid_and_unknown_lines(string line)
    {
        using var server = new GameGradeServer();
        bool fired = false;
        server.GradeReceived += (_, _) => fired = true;
        server.ProcessLine(line);
        Assert.False(fired);
    }

    [Fact]
    public void Nocar_clears_the_last_grade()
    {
        using var server = new GameGradeServer();
        bool noCar = false;
        server.NoCar += (_, _) => noCar = true;
        server.ProcessLine("grade 4");
        Assert.Equal(4, server.LastGrade);
        server.ProcessLine("nocar");
        Assert.True(noCar);
        Assert.Null(server.LastGrade);
    }

    [Fact]
    public async Task Receives_lines_over_tcp_and_tracks_the_connection()
    {
        using var server = new GameGradeServer();
        Assert.True(server.Start(port: 0));

        var grades = new List<double>();
        var gotTwo = new TaskCompletionSource();
        var disconnected = new TaskCompletionSource();
        server.GradeReceived += (_, g) => { lock (grades) { grades.Add(g); if (grades.Count == 2) gotTwo.TrySetResult(); } };
        server.ConnectionChanged += (_, connected) => { if (!connected) disconnected.TrySetResult(); };

        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", server.Port);
            var bytes = Encoding.UTF8.GetBytes("hello tmzwift-grade 1\ngrade 1.5\ngrade -2.25\n");
            await client.GetStream().WriteAsync(bytes);
            await gotTwo.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(server.IsClientConnected);
        }

        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(server.IsClientConnected);
        Assert.Equal(new[] { 1.5, -2.25 }, grades);
    }

    [Fact]
    public void Reports_a_port_that_is_already_in_use()
    {
        using var first = new GameGradeServer();
        Assert.True(first.Start(port: 0));
        using var second = new GameGradeServer();
        Assert.False(second.Start(first.Port));
        Assert.Contains("already in use", second.Error);
    }

    [Fact]
    public void Game_grade_drives_the_erg_target_through_the_mapper()
    {
        // End-to-end without the UI: plugin line → server → mapper grade → trainer ERG target.
        var world = new ZwiftKit.Simulation.SimulatedWorld();
        var session = new RideSession(world.Trainer, world.Controllers);
        session.StartAsync().Wait();
        var config = new MappingConfig();
        config.Erg.WattsPerGradePercent = 10;
        using var mapper = new GamepadMapper(session, new PreviewOnlyGamepad("test"), config);
        using var server = new GameGradeServer();
        server.GradeReceived += (_, g) => mapper.GradePercent = g;

        server.ProcessLine("grade 6");

        Assert.Equal(260, mapper.ErgTargetWatts);
        Assert.Equal(260, world.Trainer.ErgTargetWatts);
    }
}
