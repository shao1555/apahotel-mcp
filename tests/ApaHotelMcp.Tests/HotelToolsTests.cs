using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;

namespace ApaHotelMcp.Tests;

public class HotelToolsTests : IDisposable
{
    private sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
    {
        public int Requests { get; private set; }

        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri("https://example.invalid/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            Assert.Equal("/json/hotel.json", request.RequestUri!.AbsolutePath);
            Assert.Equal("cors", Assert.Single(request.Headers.GetValues("Sec-Fetch-Mode")));
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("""
                [
                  {"hotel-hotel_id":"1","hotel-hotel_attribute":"company","hotel-publish_status":"open","hotel-pref_name":"東京都","hotel-hotel_name":"新宿東","hotel-address01":"歌舞伎町"},
                  {"hotel-hotel_id":"2","hotel-hotel_attribute":"franchise","hotel-publish_status":"open","hotel-pref_name":"東京都","hotel-hotel_name":"新宿西"},
                  {"hotel-hotel_id":"3","hotel-hotel_attribute":"partner","hotel-publish_status":"open","hotel-pref_name":"東京都"},
                  {"hotel-hotel_id":"4","hotel-hotel_attribute":"company","hotel-publish_status":"closed","hotel-pref_name":"東京都"}
                ]
                """) });
        }
    }

    private readonly FakeHttp http = new();
    private readonly DirectoryInfo cache = Directory.CreateTempSubdirectory();

    private ApaHotelTools CreateTools()
    {
        var client = new ApaClient(http, NullLogger<ApaClient>.Instance);
        var catalog = new HotelCatalog(client, NullLogger<HotelCatalog>.Instance) { CacheDir = cache.FullName };
        return new(catalog, client, NullLogger<ApaHotelTools>.Instance);
    }

    [Fact]
    public async Task SearchHotels_FiltersPublishedHotelsBeforeApplyingLimit()
    {
        var tools = CreateTools();
        var result = JsonSerializer.SerializeToElement(await tools.SearchHotels(prefecture: "東京", limit: 1));
        Assert.Equal(2, result.GetProperty("total").GetInt32());
        Assert.Single(result.GetProperty("hotels").EnumerateArray());

        var match = JsonSerializer.SerializeToElement(await tools.SearchHotels("新宿　歌舞伎町"));
        var hotel = Assert.Single(match.GetProperty("hotels").EnumerateArray());
        Assert.Equal("新宿東", hotel.GetProperty("name").GetString());
        Assert.Equal(1, http.Requests);
    }

    [Fact]
    public async Task FreshCatalog_ReusesDiskCacheUntilExpired()
    {
        await CreateTools().SearchHotels();
        await CreateTools().SearchHotels();
        Assert.Equal(1, http.Requests);
        File.SetLastWriteTimeUtc(Path.Combine(cache.FullName, "hotel.json"), DateTime.UtcNow.AddHours(-25));
        await CreateTools().SearchHotels();
        Assert.Equal(2, http.Requests);
    }

    [Theory]
    [InlineData("2000-01-01", 1, 1, 1, "checkin")]
    [InlineData("2099-01-01", 15, 1, 1, "nights")]
    [InlineData("2099-01-01", 1, 7, 1, "adults")]
    [InlineData("2099-01-01", 1, 1, 11, "rooms")]
    public async Task InvalidStay_FailsBeforeHttp(string date, int nights, int adults, int rooms, string field)
    {
        var error = await Assert.ThrowsAsync<McpException>(() =>
            CreateTools().GetHotelPrices("1", date, nights, adults, rooms));
        Assert.Contains(field, error.Message);
        Assert.Equal(0, http.Requests);
    }

    public void Dispose()
    {
        http.Dispose();
        cache.Delete(true);
    }
}
