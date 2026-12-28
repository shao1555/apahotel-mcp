using ApaHotelMcp;
using ModelContextProtocol;

namespace ApaHotelMcp.Tests;

/// <summary>
/// get_roomtypelist.jsp の HTML 断片の読み取り。
/// HTML は実際の応答から、読み取りに関係する要素だけを残して組み立てている。
/// </summary>
public class RoomTypeListParserTests
{
    private static string Item(int roomTypeId, string title, params string[] infoTexts)
    {
        var infos = string.Concat(infoTexts.Select(t =>
            $"""<li class="p-hotelWrap__roomtypeList__item__infoList__item"><span class="p-hotelWrap__roomtypeList__item__infoList__item__text">{t}</span></li>"""));
        return $"""
            <div class="js-roomtypeItem p-hotelWrap__roomtypeList__item dp-flex" data-bed="1">
              <h3 class="js-itemTitle p-hotelWrap__roomtypeList__item__title">{title}</h3>
              <div class="js-itemInfoWrap"><ul class="p-hotelWrap__roomtypeList__item__infoList">{infos}</ul></div>
              <div class="p-hotelWrap__roomtypeList__item__planList">
                <div class="p-hotelWrap__roomtypeList__item__planList__item">
                  <input type="radio" class="js-planItem c-rsvRadio__input" name="plan_{roomTypeId}" value="3" data-room="{roomTypeId}">
                  <span class="p-hotelWrap__roomtypeList__item__planList__item__label__inner__planName">素泊まりプラン</span>
                  <span class="p-hotelWrap__roomtypeList__item__planList__item__label__inner__planCheckinout">チェックイン：15:00～29:00</span>
                  <span class="p-hotelWrap__roomtypeList__item__planList__item__label__inner__planPrice">6,500円<span class="js-priceDiff" data-room="{roomTypeId}" data-plan="3"></span></span>
                </div>
              </div>
              <form id="js-roomForm--{roomTypeId}" name="reservation_form" action="/apacustom/apa_hotel_reserve_login_check.jsp" method="get">
                <input type="hidden" name="econ_hotel_id" value="680">
                <input type="hidden" name="room_type" value="{roomTypeId}">
                <input type="hidden" name="people_no" value="2">
              </form>
            </div>
            """;
    }

    [Fact]
    public void 部屋タイプごとの仕様とプランを読み取る()
    {
        var html = Item(2, "スタンダードルーム（2名利用）【禁煙室】", "ベッド数1台", "11 平米", "2～2名", "ベッド幅140cm", "バスタブ付き", "禁煙");

        var room = Assert.Single(ApaClient.ParseRoomTypes(html));

        Assert.Equal(new RoomSpec(2, "スタンダードルーム（2名利用）【禁煙室】", 1, 140, 11m, "2～2名"), room.Spec);
        Assert.Equal(["バスタブ付き", "禁煙"], room.Features);
        var plan = Assert.Single(room.Plans);
        Assert.Equal(3, plan.PlanId);
        Assert.Equal(6500, plan.TotalPrice);
        Assert.Contains("room_type=2", plan.ReserveUrl);
        Assert.EndsWith("&plan_id=3", plan.ReserveUrl);
    }

    [Fact]
    public void 全角数字の仕様も読み取る()
    {
        var html = Item(3, "スーペリアルーム", "ベッド数１台", "１４ 平米", "１～２名", "ベッド幅１４０cm");

        var room = Assert.Single(ApaClient.ParseRoomTypes(html));

        Assert.Equal(1, room.Spec.BedCount);
        Assert.Equal(140, room.Spec.BedWidthCm);
        Assert.Equal(14m, room.Spec.SizeSqm);
        Assert.NotNull(room.Spec.Capacity);
    }

    [Fact]
    public void 読み取れない仕様の項目だけを_null_にする()
    {
        // 桁数が int に収まらない値は読めないが、ほかの項目と部屋そのものは返す
        var html = Item(4, "ツイン", "ベッド数2台", "17 平米", "ベッド幅99999999999cm");

        var room = Assert.Single(ApaClient.ParseRoomTypes(html));

        Assert.Equal(2, room.Spec.BedCount);
        Assert.Equal(17m, room.Spec.SizeSqm);
        Assert.Null(room.Spec.BedWidthCm);
    }

    [Fact]
    public void 正常な部屋なしの応答は空のリストにする()
    {
        // 販売期間外や定員超えのときに実際に返る応答
        const string html = """
            <div id="js-roomtypeListNone" class="p-hotelWrap__roomtypeList__item">
              <p>お探しの条件では該当のプランが見つかりませんでした。<br>条件を変更して再度検索してください。</p>
            </div>
            """;

        Assert.Empty(ApaClient.ParseRoomTypes(html));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body><h1>ただいまアクセスが集中しております</h1></body></html>")]
    public void 部屋も部屋なしの目印もない応答は取得エラーにする(string html)
    {
        Assert.Throws<McpException>(() => ApaClient.ParseRoomTypes(html));
    }

    [Fact]
    public void 部屋があるのに部屋タイプ_ID_が一つも読めない応答は取得エラーにする()
    {
        var html = Item(5, "ダブル", "ベッド数1台").Replace("data-room=\"5\"", "");

        Assert.Throws<McpException>(() => ApaClient.ParseRoomTypes(html));
    }
}
