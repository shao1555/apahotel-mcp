using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace ApaHotelMcp.E2E;

public class HotelE2ETests
{
    [Fact]
    public async Task SearchHotels_ThenGetRoomTypesByHotelId()
    {
        var cache = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var transport = new StdioClientTransport(new()
            {
                Command = "dotnet",
                Arguments = [Path.Combine(AppContext.BaseDirectory, "apahotel-mcp.dll")],
                EnvironmentVariables = new Dictionary<string, string?> { ["XDG_CACHE_HOME"] = cache.FullName }
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

            async Task<JsonElement> Call(string tool, Dictionary<string, object?> args)
            {
                var result = await client.CallToolAsync(tool, args, cancellationToken: timeout.Token);
                var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
                Assert.False(result.IsError == true, text);
                return JsonSerializer.Deserialize<JsonElement>(text);
            }

            var search = await Call("search_hotels", new() { ["keyword"] = "新宿 歌舞伎町", ["prefecture"] = "東京" });
            var hotels = search.GetProperty("hotels");
            Assert.NotEmpty(hotels.EnumerateArray());
            var hotel = hotels[0];
            Assert.Equal("東京都", hotel.GetProperty("prefecture").GetString());
            var id = hotel.GetProperty("hotel_id").GetInt32();
            var date = DateTime.UtcNow.AddDays(45).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var result = await Call("get_room_types", new() { ["hotel"] = id.ToString(), ["checkin"] = date, ["adults"] = 2 });
            Assert.Equal(id, result.GetProperty("hotel").GetProperty("hotel_id").GetInt32());
            Assert.Equal(date, result.GetProperty("stay").GetProperty("checkin").GetString());
            // 満室は正常な応答。空室があればプランと予約リンクも検証する。
            Assert.All(result.GetProperty("room_types").EnumerateArray(), room =>
            {
                Assert.True(room.GetProperty("room_type_id").GetInt32() > 0);
                var plan = room.GetProperty("cheapest");
                Assert.True(plan.GetProperty("total_price").GetInt32() > 0);
                Assert.StartsWith("https://www.apahotel.com/", plan.GetProperty("reserve_url").GetString());
            });
        }
        finally
        {
            cache.Delete(true);
        }
    }
}
