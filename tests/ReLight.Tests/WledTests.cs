using System.Net;
using System.Net.Sockets;
using ReLight.Core;

namespace ReLight.Tests;

public class WledPacketTests
{
    [Fact]
    public void ShortStrip_OnePacketWithPush()
    {
        var rgb = new byte[130 * 3];
        rgb[0] = 10; rgb[1] = 20; rgb[2] = 30;
        var packets = WledOutput.BuildPackets(rgb, 5);

        var p = Assert.Single(packets);
        Assert.Equal(10 + 390, p.Length);
        Assert.Equal(0x41, p[0]);              // version 1 + push
        Assert.Equal(5, p[1]);                 // sequence
        Assert.Equal(0x0B, p[2]);              // RGB, 8 bits
        Assert.Equal(1, p[3]);                 // display
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, p[4..8]);
        Assert.Equal(new byte[] { 390 >> 8, 390 & 0xFF }, p[8..10]);
        Assert.Equal(new byte[] { 10, 20, 30 }, p[10..13]);
    }

    [Fact]
    public void LongStrip_SplitsWithPushOnlyOnTheLast()
    {
        var rgb = new byte[600 * 3]; // 1800 bytes: 1440 + 360
        rgb[1440] = 99;
        var packets = WledOutput.BuildPackets(rgb);

        Assert.Equal(2, packets.Count);
        Assert.Equal(0x40, packets[0][0]);
        Assert.Equal(0x41, packets[1][0]);
        Assert.Equal(1440, (packets[0][8] << 8) | packets[0][9]);
        Assert.Equal(1440, (packets[1][4] << 24) | (packets[1][5] << 16) | (packets[1][6] << 8) | packets[1][7]); // offset in bytes
        Assert.Equal(360, (packets[1][8] << 8) | packets[1][9]);
        Assert.Equal(99, packets[1][10]);
    }
}

public class WledAddressTests
{
    [Fact]
    public void HalfTypedAddress_IsNotUsed()
    {
        using var wled = new WledOutput();
        wled.Configure(true, "192");
        Assert.False(wled.Active);
        wled.Configure(true, "192.168.1");
        Assert.False(wled.Active);
        wled.Configure(true, "127.0.0.1");
        Assert.True(wled.Active);
        wled.Configure(false, "127.0.0.1");
        Assert.False(wled.Active);
    }

    /// <summary>A name is looked up in the background: the frame loop that calls Configure never waits for the network.</summary>
    [Fact]
    public void HostName_DoesNotHoldUpTheCaller()
    {
        using var wled = new WledOutput();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 50; i++) wled.Configure(true, "no-such-wled.invalid");
        Assert.True(clock.ElapsedMilliseconds < 200, $"{clock.ElapsedMilliseconds} ms");
        Assert.False(wled.Active);
    }

    [Fact]
    public async Task HostName_ResolvesInTheBackground()
    {
        using var wled = new WledOutput();
        for (int i = 0; i < 40 && !wled.Active; i++)
        {
            wled.Configure(true, "localhost");
            await Task.Delay(50);
        }
        Assert.True(wled.Active);
    }
}

public class WledInfoTests
{
    /// <summary>A fake WLED answering /json/info the way the real one does (trimmed).</summary>
    [Fact]
    public async Task Ask_ReadsNameAndLedCount()
    {
        int port = 18000 + Random.Shared.Next(1000);
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var serve = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            Assert.Equal("/json/info", ctx.Request.Url!.AbsolutePath);
            var body = System.Text.Encoding.UTF8.GetBytes("""{"ver":"0.15.0","leds":{"count":130,"pwr":0,"fps":42},"name":"WLED-Kitchen","udpport":21324,"live":false}""");
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(body);
            ctx.Response.Close();
        });

        var info = await WledOutput.AskAsync($"localhost:{port}");
        await serve;

        Assert.NotNull(info);
        Assert.Equal("WLED-Kitchen", info.Name);
        Assert.Equal(130, info.LedCount);
    }

    [Fact]
    public async Task Ask_NothingThere_ReturnsNull()
    {
        Assert.Null(await WledOutput.AskAsync("127.0.0.1:1", 500));
    }
}

[Collection("Screen capture")]
public class WledEngineTests
{
    /// <summary>
    /// No COM strip at all, only WLED: a real UDP receiver on this computer gets the frame,
    /// in plain RGB even when the COM strip's color order is different.
    /// </summary>
    [Fact]
    public void WledAlone_GetsTheColorInRgb()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, WledOutput.Port));
        receiver.Client.ReceiveTimeout = 3000;
        var s = new AppSettings
        {
            Mode = LightMode.Color,
            SolidColor = "#FF8000",
            ColorOrder = "GRB",
            Layout = new StripLayout { Top = 4, Right = 2, Bottom = 4, Left = 2 },
            WledEnabled = true,
            WledHost = "127.0.0.1",
        };
        using var device = new AdalightDevice(); // never connected
        var engine = new LightEngine(s, device);
        engine.Start();
        try
        {
            IPEndPoint? from = null;
            var p = receiver.Receive(ref from);
            Assert.Equal(0x41, p[0]);
            Assert.Equal(12 * 3, (p[8] << 8) | p[9]);
            Assert.Equal(new byte[] { 255, 128, 0 }, p[10..13]);
        }
        finally
        {
            engine.Dispose();
        }
    }

    [Fact]
    public void WledOff_SendsNothing()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, WledOutput.Port));
        receiver.Client.ReceiveTimeout = 700;
        var s = new AppSettings { Mode = LightMode.Color, WledEnabled = false, WledHost = "127.0.0.1" };
        using var device = new AdalightDevice();
        var engine = new LightEngine(s, device);
        engine.Start();
        try
        {
            IPEndPoint? from = null;
            Assert.Throws<SocketException>(() => receiver.Receive(ref from));
        }
        finally
        {
            engine.Dispose();
        }
    }
}
