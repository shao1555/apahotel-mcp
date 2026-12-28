using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using ModelContextProtocol;
using Microsoft.Extensions.Logging;

namespace ApaHotelMcp;

/// <summary>
/// アパホテル公式サイトのホテル詳細ページが内部で呼んでいるエンドポイントのクライアント。
/// サイト側の負荷を避けるため同時リクエスト数を絞っている。
/// </summary>
public sealed partial class ApaClient(IHttpClientFactory httpClientFactory, ILogger<ApaClient> logger)
{
    public const string HttpClientName = "apahotel";

    private static readonly SemaphoreSlim Throttle = new(4);
    private static readonly HtmlParser Parser = new();

    private HttpClient Http => httpClientFactory.CreateClient(HttpClientName);

    public async Task<byte[]> GetHotelMasterJsonAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "json/hotel.json");
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/javascript, */*; q=0.01");
        // Sec-Fetch-* が無いと、古い Chrome の UA と組み合わさったときに Akamai が 403 を返す
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
        return await SendBytesAsync(req, ct);
    }

    /// <summary>ホテル詳細ページの HTML から予約システム側のホテル ID（econ_hotel_id）を取り出す。</summary>
    public async Task<int?> FetchEconHotelIdAsync(string hotelPageUrl, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, hotelPageUrl);
        req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "none");
        req.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
        var html = await SendStringAsync(req, ct);
        var m = EconIdRegex().Match(html);
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// 指定日程で予約可能なプラン × 部屋タイプと合計料金（税込）を取得する。
    /// 満室の部屋タイプは結果に含まれない。
    /// </summary>
    public async Task<IReadOnlyList<PlanRoomPrice>> GetPlanListAsync(
        Hotel hotel, int econHotelId, DateOnly checkIn, int nights, int adults, int rooms, MealType meal, CancellationToken ct)
    {
        var checkOut = checkIn.AddDays(nights);
        // ブラウザの JS は未選択項目を parseInt("") = NaN のまま送っており、サーバーもそれを「指定なし」と解釈する
        var form = new Dictionary<string, string>
        {
            // 予約リンクの生成にのみ使われる。空室検索自体は eHotelId だけで決まる
            ["hotelId"] = hotel.HotelId.ToString(CultureInfo.InvariantCulture),
            ["hotelNo"] = hotel.HotelNo.ToString(CultureInfo.InvariantCulture),
            ["eHotelId"] = econHotelId.ToString(CultureInfo.InvariantCulture),
            ["checkin"] = checkIn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["checkout"] = checkOut.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["stayCount"] = nights.ToString(CultureInfo.InvariantCulture),
            ["roomNumber"] = rooms.ToString(CultureInfo.InvariantCulture),
            ["peopleCount"] = adults.ToString(CultureInfo.InvariantCulture),
            ["children1"] = "", ["children2"] = "", ["children3"] = "",
            ["children4"] = "", ["children5"] = "", ["children6"] = "",
            ["budget"] = "NaN",
            ["plan"] = meal.ToPlanParam(),
            ["smoking"] = "0",
            ["roomType"] = "NaN",
            ["langCode"] = "ja_jp",
        };
        var html = await PostFormStringAsync("apacustom/get_planlist.jsp", form, ct);
        return ParsePlanList(html);
    }

    internal static IReadOnlyList<PlanRoomPrice> ParsePlanList(string html)
    {
        var doc = Parser.ParseDocument(html);
        var results = new List<PlanRoomPrice>();
        foreach (var plan in doc.QuerySelectorAll(".p-hotelWrap__planList__item"))
        {
            var planName = Clean(plan.QuerySelector(".p-hotelWrap__planList__item__title")?.TextContent);
            foreach (var row in plan.QuerySelectorAll(".p-hotelWrap__planList__item__planMenu__main__recordWrap"))
            {
                var roomName = Clean(row.QuerySelector("[class*='record--roomType']")?.TextContent);
                var priceText = row.QuerySelector("[class*='record--price']")?.TextContent ?? "";
                var digits = new string(priceText.Where(char.IsAsciiDigit).ToArray());
                var form = row.QuerySelector("form[name='reservation_form']");
                if (digits.Length == 0 || form is null) continue;

                var inputs = form.QuerySelectorAll("input[type='hidden']")
                    .Select(i => (Name: i.GetAttribute("name") ?? "", Value: i.GetAttribute("value") ?? ""))
                    .Where(i => i.Name.Length > 0)
                    .ToList();
                string Field(string name) => inputs.FirstOrDefault(i => i.Name == name).Value ?? "";

                var action = form.GetAttribute("action") ?? "/apacustom/apa_hotel_reserve_login_check.jsp";
                var query = string.Join("&", inputs.Select(i => $"{Uri.EscapeDataString(i.Name)}={Uri.EscapeDataString(i.Value)}"));

                results.Add(new PlanRoomPrice(
                    PlanId: int.TryParse(Field("plan_id"), out var pid) ? pid : 0,
                    PlanName: planName,
                    RoomTypeId: int.TryParse(Field("room_type"), out var rid) ? rid : 0,
                    RoomTypeName: roomName,
                    TotalPrice: int.Parse(digits, CultureInfo.InvariantCulture),
                    ReserveUrl: new Uri(new Uri("https://www.apahotel.com/"), action) + "?" + query));
            }
        }
        return results;
    }

    /// <summary>
    /// ホテルの部屋タイプページ（/roomtype/）が使う一覧から、部屋タイプごとの仕様・設備・選べるプランと料金を取得する。
    /// 指定した日程・人数で予約可能な部屋タイプだけが返り、ホテルの全客室の一覧ではない。
    /// </summary>
    public async Task<IReadOnlyList<RoomTypeOffer>> GetRoomTypesAsync(
        Hotel hotel, int econHotelId, DateOnly checkIn, int nights, int adults, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["hotelId"] = hotel.HotelId.ToString(CultureInfo.InvariantCulture),
            ["hotelNo"] = hotel.HotelNo.ToString(CultureInfo.InvariantCulture),
            ["eHotelId"] = econHotelId.ToString(CultureInfo.InvariantCulture),
            ["checkin"] = checkIn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["checkout"] = checkIn.AddDays(nights).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["stayCount"] = nights.ToString(CultureInfo.InvariantCulture),
            ["peopleCount"] = adults.ToString(CultureInfo.InvariantCulture),
            ["children1"] = "", ["children2"] = "", ["children3"] = "",
            ["children4"] = "", ["children5"] = "", ["children6"] = "",
            ["roomType"] = "",
            ["langCode"] = "ja_jp",
        };
        return ParseRoomTypes(await PostFormStringAsync("apacustom/get_roomtypelist.jsp", form, ct));
    }

    /// <summary>
    /// 部屋タイプ一覧の HTML を読む。予約できる部屋がない正常な応答は空のリストを返し、
    /// エラー画面など想定外の応答は「満室」と誤って案内しないよう例外にする。
    /// </summary>
    internal static IReadOnlyList<RoomTypeOffer> ParseRoomTypes(string html)
    {
        var doc = Parser.ParseDocument(html);
        var items = doc.QuerySelectorAll(".js-roomtypeItem");
        if (items.Length == 0)
        {
            // 予約できる部屋がないときは #js-roomtypeListNone だけが返る（サイトの JS も同じ要素で判定している）
            if (doc.QuerySelector("#js-roomtypeListNone") is not null) return [];
            throw new McpException("アパホテルのサイトから部屋タイプの一覧を読み取れませんでした（想定外の応答）。時間をおいて再試行するか、公式サイトで確認してください。");
        }

        var results = new List<RoomTypeOffer>();
        foreach (var item in items)
        {
            // 部屋タイプ ID は各プランのラジオボタンの data-room にだけ載っている（get_planlist.jsp の room_type と同じ値）
            if (!int.TryParse(item.QuerySelector("input.js-planItem[data-room]")?.GetAttribute("data-room"),
                    CultureInfo.InvariantCulture, out var typeId)) continue;

            int? bedCount = null, bedWidth = null;
            decimal? size = null;
            string? capacity = null;
            var features = new List<string>();
            foreach (var t in item.QuerySelectorAll("[class$='__infoList__item__text']").Select(e => Clean(e.TextContent)))
            {
                // 全角数字や「㎡」の表記揺れを吸収するため、数値の判定は NFKC で正規化した文字列で行う。
                // 読み取れない値はその項目だけ null にし、部屋そのものは返す
                var n = t.Normalize(NormalizationForm.FormKC);
                if (BedCountRegex().Match(n) is { Success: true } bc) bedCount = ParseIntOrNull(bc.Groups[1].Value);
                else if (BedWidthRegex().Match(n) is { Success: true } bw) bedWidth = ParseIntOrNull(bw.Groups[1].Value);
                else if (SizeRegex().Match(n) is { Success: true } sz)
                    size = decimal.TryParse(sz.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s) ? s : null;
                else if (CapacityRegex().IsMatch(n)) capacity = t.Replace(" ", "");
                else if (t.Length > 0) features.Add(t);
            }
            var spec = new RoomSpec(typeId, Clean(item.QuerySelector(".js-itemTitle")?.TextContent), bedCount, bedWidth, size, capacity);
            results.Add(new RoomTypeOffer(spec, features, ParseRoomPlans(item)));
        }
        if (results.Count == 0)
            throw new McpException("アパホテルのサイトの部屋タイプ一覧から部屋タイプを読み取れませんでした（想定外の応答）。時間をおいて再試行するか、公式サイトで確認してください。");
        return results;
    }

    private static int? ParseIntOrNull(string digits) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static List<RoomPlanOffer> ParseRoomPlans(AngleSharp.Dom.IElement item)
    {
        // 予約ボタンのフォームに日程・人数・部屋タイプが入っていて、JS が選んだプランの plan_id を足して送信する
        var form = item.QuerySelector("form[name='reservation_form']");
        var action = form?.GetAttribute("action") ?? "/apacustom/apa_hotel_reserve_login_check.jsp";
        var baseQuery = form is null
            ? ""
            : string.Join("&", form.QuerySelectorAll("input[type='hidden']")
                .Select(i => (Name: i.GetAttribute("name") ?? "", Value: i.GetAttribute("value") ?? ""))
                .Where(i => i.Name.Length > 0)
                .Select(i => $"{Uri.EscapeDataString(i.Name)}={Uri.EscapeDataString(i.Value)}"));
        var reserveBase = new Uri(new Uri("https://www.apahotel.com/"), action) + "?" + baseQuery;

        var plans = new List<RoomPlanOffer>();
        foreach (var p in item.QuerySelectorAll("[class$='__planList__item']"))
        {
            if (!int.TryParse(p.QuerySelector("input.js-planItem")?.GetAttribute("value"), CultureInfo.InvariantCulture, out var planId)) continue;
            // 料金欄には選択中のプランとの差額（js-priceDiff）が JS で書き込まれるので、それを除いて読む
            var priceEl = p.QuerySelector("[class$='__planPrice']");
            var priceText = priceEl?.TextContent ?? "";
            if (priceEl?.QuerySelector(".js-priceDiff")?.TextContent is { Length: > 0 } diff) priceText = priceText.Replace(diff, "");
            var digits = new string(priceText.Normalize(NormalizationForm.FormKC).Where(char.IsAsciiDigit).ToArray());
            plans.Add(new RoomPlanOffer(
                planId,
                Clean(p.QuerySelector("[class$='__planName']")?.TextContent),
                Clean(p.QuerySelector("[class$='__planCheckinout']")?.TextContent) is { Length: > 0 } ci ? ci : null,
                ParseIntOrNull(digits),
                $"{reserveBase}&plan_id={planId}"));
        }
        return plans;
    }

    /// <summary>ホテルの販売中プランと、プランごとの部屋タイプ一覧。</summary>
    public async Task<IReadOnlyList<(int PlanId, string PlanName, IReadOnlyList<(int TypeId, string TypeName)> RoomTypes)>>
        GetPlanMasterAsync(int econHotelId, int adults, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["method"] = "post",
            ["econ_hotel_id"] = econHotelId.ToString(CultureInfo.InvariantCulture),
            ["num_adults"] = adults.ToString(CultureInfo.InvariantCulture),
            ["usecorp"] = "0",
        };
        using var json = JsonDocument.Parse(await PostFormStringAsync("apacustom/apa_hotel_calendar_master_json.jsp", form, ct));
        if (!json.RootElement.TryGetProperty("PLANS", out var plans) || plans.ValueKind != JsonValueKind.Array) return [];

        return plans.EnumerateArray().Select(p => (
            PlanId: int.Parse(p.GetProperty("PLN_ID").GetString()!, CultureInfo.InvariantCulture),
            PlanName: Clean(p.GetProperty("PLN_NAME").GetString()),
            RoomTypes: (IReadOnlyList<(int, string)>)p.GetProperty("ROOM_INFO").EnumerateArray()
                .Select(r => (int.Parse(r.GetProperty("TYPE_ID").GetString()!, CultureInfo.InvariantCulture),
                              Clean(r.GetProperty("TYPE_NAME").GetString())))
                .ToList()))
            .ToList();
    }

    /// <summary>
    /// 1 か月分の日別空室数と大人 1 名あたり 1 泊料金（税込）。
    /// 料金が 0 の日は販売期間外、空室数が 0 の日は満室。
    /// </summary>
    public async Task<IReadOnlyDictionary<DateOnly, (int RoomsLeft, int PricePerAdult)>> GetMonthCalendarAsync(
        int econHotelId, int planId, int roomTypeId, int year, int month, int adults, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["method"] = "post",
            ["econ_hotel_id"] = econHotelId.ToString(CultureInfo.InvariantCulture),
            ["room_type"] = roomTypeId.ToString(CultureInfo.InvariantCulture),
            ["year"] = year.ToString(CultureInfo.InvariantCulture),
            ["month"] = month.ToString(CultureInfo.InvariantCulture),
            ["people_count"] = adults.ToString(CultureInfo.InvariantCulture),
            ["plan_id"] = planId.ToString(CultureInfo.InvariantCulture),
            ["stay_count"] = "1",
            ["children1"] = "", ["children2"] = "", ["children3"] = "",
            ["children4"] = "", ["children5"] = "", ["children6"] = "",
            ["usecorp"] = "0",
        };
        using var json = JsonDocument.Parse(await PostFormStringAsync("apacustom/apa_hotel_calendar_json.jsp", form, ct));
        var root = json.RootElement;
        if (root.TryGetProperty("ERR_CODE", out var err) && err.GetString() is { Length: > 0 } code)
        {
            logger.LogDebug("calendar error {Code} hotel={Hotel} plan={Plan} room={Room}", code, econHotelId, planId, roomTypeId);
            return new Dictionary<DateOnly, (int, int)>();
        }

        var roomInfo = root.GetProperty("PLAN")[0].GetProperty("ROOM_INFO")[0];
        if (!roomInfo.TryGetProperty("ROOM_COUNT", out var counts) || counts.ValueKind != JsonValueKind.Object)
            return new Dictionary<DateOnly, (int, int)>();
        var charges = roomInfo.GetProperty("ROOM_CHARGE_LIST");

        var result = new Dictionary<DateOnly, (int, int)>();
        foreach (var day in counts.EnumerateObject())
        {
            var date = DateOnly.ParseExact(day.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var left = ReadInt(day.Value);
            var price = charges.TryGetProperty(day.Name, out var c) && c.TryGetProperty("PSN_CHG_ADULT", out var p) ? ReadInt(p) : 0;
            result[date] = (left, price);
        }
        return result;
    }

    private static int ReadInt(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetInt32(),
        JsonValueKind.String when int.TryParse(e.GetString(), CultureInfo.InvariantCulture, out var v) => v,
        _ => 0,
    };

    private async Task<string> PostFormStringAsync(string path, Dictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/javascript, */*; q=0.01");
        req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        req.Headers.TryAddWithoutValidation("Origin", "https://www.apahotel.com");
        req.Headers.TryAddWithoutValidation("Referer", "https://www.apahotel.com/");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
        return await SendStringAsync(req, ct);
    }

    private async Task<string> SendStringAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var bytes = await SendBytesAsync(req, ct);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    private async Task<byte[]> SendBytesAsync(HttpRequestMessage req, CancellationToken ct)
    {
        await Throttle.WaitAsync(ct);
        try
        {
            var http = Http;
            var requestHost = (req.RequestUri!.IsAbsoluteUri ? req.RequestUri : new Uri(http.BaseAddress!, req.RequestUri)).Host;
            using var res = await http.SendAsync(req, ct);
            // 混雑時は Queue-it の待合室（別ホスト）に転送される。そのページを読むと「部屋が 0 件」=満室と誤認するのでエラーにする
            if (res.RequestMessage?.RequestUri is { } finalUri && finalUri.Host != requestHost)
                throw new McpException($"アパホテルのサイトが混雑しており、待合室（{finalUri.Host}）に転送されました。時間をおいて再試行するか、公式サイトで確認してください。");
            if (res.StatusCode == HttpStatusCode.Forbidden)
                throw new McpException("アパホテルのサイトにアクセスを拒否されました (403)。時間をおいて再試行してください。");
            if (!res.IsSuccessStatusCode)
                throw new McpException($"アパホテルのサイトがエラーを返しました: {(int)res.StatusCode} {req.RequestUri}");
            return await res.Content.ReadAsByteArrayAsync(ct);
        }
        finally
        {
            Throttle.Release();
        }
    }

    private static string Clean(string? s) => WhitespaceRegex().Replace(s ?? "", " ").Trim();

    [GeneratedRegex("""(?:ehotelid="|req_econ_hotel_id" value=")(\d+)""")]
    private static partial Regex EconIdRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    // 以下の部屋仕様の正規表現は NFKC で正規化した文字列に使う。
    // .NET の \d は全角数字にもマッチして int.Parse で失敗するため、数字は [0-9] で書く。
    // NFKC では「㎡」「m²」は「m2」に、「～」（全角チルダ）は「~」になる
    [GeneratedRegex(@"^ベッド数\s*([0-9]+)\s*台")]
    private static partial Regex BedCountRegex();

    [GeneratedRegex(@"^ベッド幅\s*([0-9]+)\s*cm")]
    private static partial Regex BedWidthRegex();

    [GeneratedRegex(@"^([0-9]+(?:\.[0-9]+)?)\s*(?:平米|m2)$")]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"^[0-9]+\s*(?:[~〜-]\s*[0-9]+\s*)?名$")]
    private static partial Regex CapacityRegex();
}
