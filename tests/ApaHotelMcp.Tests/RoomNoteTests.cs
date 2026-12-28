using ApaHotelMcp;

namespace ApaHotelMcp.Tests;

/// <summary>部屋名と仕様は、いずれも実際に get_roomtypelist.jsp が返したもの。</summary>
public class RoomNoteTests
{
    private static string? Note(string name, int? beds, string? width, string? size, int adults) =>
        ApaHotelTools.RoomNote(name, new RoomSpec(1, name, beds, width, size, null), adults);

    [Fact]
    public void 人数がベッド数より多い部屋にはベッドの共有を注記する() =>
        Assert.Equal("2 名でベッド 1 台を共有する（ベッド幅140cm、14 平米）。", Note("スーペリアルーム 【禁煙室】", 1, "ベッド幅140cm", "14 平米", 2));

    [Fact]
    public void ベッドが人数分ある部屋には注記しない() =>
        Assert.Null(Note("ツイン 禁煙室", 2, "ベッド幅113cm", "17 平米", 2));

    [Theory]
    [InlineData("セミダブル 禁煙室")]
    [InlineData("部屋タイプおまかせ 禁煙室")]
    public void ベッド数の記載がない部屋は_2_名以上なら確認を促す(string name)
    {
        Assert.Contains("ベッド数の記載がない", Note(name, null, null, null, 2));
        Assert.Null(Note(name, null, null, null, 1));
    }

    [Theory]
    [InlineData("【シングル×シングル】コネクトツインルーム22㎡　2名利用　禁煙室")]
    [InlineData("コネクトシングル 禁煙")]
    [InlineData("【キング×キング】コネクティング 2名利用 禁煙室")]
    public void コネクトルームは部屋の構成を断定しない(string name)
    {
        var note = Note(name, 2, "ベッド幅140cm", "22 平米", 2);

        Assert.Contains("コネクトルーム", note);
        Assert.DoesNotContain("シングル", note);
        Assert.DoesNotContain("共有", note);
    }

    [Theory]
    // 上越妙高はツイン 2 室、さいたま新都心駅西はシングル 2 室だが、ベッド数は 1 部屋分しか表示されない
    [InlineData("【本館：最上階】コネクティングルーム◇禁煙室◇", 2, 4)]
    [InlineData("【シングル×シングル】コネクトツインルーム（2名利用）全室禁煙", 1, 2)]
    public void コネクトルームの表示ベッド数が人数より少なくても共有とは断定しない(string name, int beds, int adults)
    {
        var note = Note(name, beds, "ベッド幅120cm", "29 平米", adults);

        Assert.Contains($"表示のベッド数は {beds} 台で {adults} 名より少ない", note);
        Assert.DoesNotContain("台を共有する", note);
    }

    [Fact]
    public void つなげて使えるだけの通常の客室はコネクトルームとして扱わない() =>
        Assert.Null(Note("【リノベーション和洋室】 ◇禁煙室◇2部屋までコネクト可能(2室予約は必要)", 2, "ベッド幅120cm", null, 2));
}
