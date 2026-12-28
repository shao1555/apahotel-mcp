using ApaHotelMcp;
using ModelContextProtocol;

namespace ApaHotelMcp.Tests;

/// <summary>
/// get_roomtypelist.jsp の HTML 断片の読み取り。
/// HTML は実際の応答から、読み取りに関係する要素だけを残して組み立てている。
/// </summary>
public class RoomTypeListParserTests
{
    private static string Item(int roomTypeId, string title, string dataBed, params (string Icon, string Text)[] infos)
    {
        const string c = "p-hotelWrap__roomtypeList__item__infoList__item";
        var list = string.Concat(infos.Select(i =>
            $"""<li class="{c} dp-flex flex-vc"><span class="{c}__icon"><i class="apaicon-{i.Icon}"></i></span><span class="{c}__text"> {i.Text} </span></li>"""));
        return $"""
            <div class="js-roomtypeItem p-hotelWrap__roomtypeList__item dp-flex" data-bed="{dataBed}">
              <h3 class="js-itemTitle p-hotelWrap__roomtypeList__item__title">{title}</h3>
              <div class="js-itemInfoWrap"><ul class="p-hotelWrap__roomtypeList__item__infoList dp-flex">{list}</ul></div>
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
        var html = Item(2, "スタンダードルーム（2名利用）【禁煙室】", "1",
            ("bed", "ベッド数1台"), ("scale", "11 平米"), ("people", "2～2名"), ("arrow-both", "ベッド幅140cm"), ("info", "バスタブ付き"), ("nosmoking", "禁煙"));

        var room = Assert.Single(ApaClient.ParseRoomTypes(html));

        Assert.Equal(new RoomSpec(2, "スタンダードルーム（2名利用）【禁煙室】", 1, "ベッド幅140cm", "11 平米", "2～2名"), room.Spec);
        Assert.Equal(["バスタブ付き", "禁煙"], room.Features);
        var plan = Assert.Single(room.Plans);
        Assert.Equal(3, plan.PlanId);
        Assert.Equal(6500, plan.TotalPrice);
        Assert.Contains("room_type=2", plan.ReserveUrl);
        Assert.EndsWith("&plan_id=3", plan.ReserveUrl);
    }

    [Fact]
    public void 仕様はサイトの表記のまま返す()
    {
        // 全角数字や畳でも、変換せずそのまま渡す
        var html = Item(8, "和室", "", ("scale", "１０ 畳"), ("people", "１～５名"), ("arrow-both", "ベッド幅１４０cm"));

        var room = Assert.Single(ApaClient.ParseRoomTypes(html));

        Assert.Equal(new RoomSpec(8, "和室", null, "ベッド幅１４０cm", "１０ 畳", "１～５名"), room.Spec);
    }

    [Fact]
    public void 補足として書かれたベッド幅は設備欄に残す()
    {
        // TKP札幌駅前のトリプル。代表の幅とは別に、内訳が設備欄にある
        var html = Item(6, "トリプル 喫煙室", "3", ("bed", "ベッド数3台"), ("arrow-both", "ベッド幅110cm"), ("info", "ベッド幅110cm×2台、84cm×1台"));

        var room = Assert.Single(ApaClient.ParseRoomTypes(html));

        Assert.Equal("ベッド幅110cm", room.Spec.BedWidth);
        Assert.Equal(["ベッド幅110cm×2台、84cm×1台"], room.Features);
    }

    [Fact]
    public void ベッド数も広さも載っていない部屋を読み取る()
    {
        // 水戸駅北のセミダブル
        var html = Item(7, "セミダブル 禁煙室", "", ("people", "2～2名"), ("nosmoking", "禁煙"));

        var room = Assert.Single(ApaClient.ParseRoomTypes(html));

        Assert.Equal(new RoomSpec(7, "セミダブル 禁煙室", null, null, null, "2～2名"), room.Spec);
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
        var html = Item(5, "ダブル", "1").Replace("data-room=\"5\"", "");

        Assert.Throws<McpException>(() => ApaClient.ParseRoomTypes(html));
    }
}
