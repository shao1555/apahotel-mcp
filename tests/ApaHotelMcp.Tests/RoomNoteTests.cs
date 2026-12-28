using ApaHotelMcp;

namespace ApaHotelMcp.Tests;

public class RoomNoteTests
{
    [Fact]
    public void 人数がベッド数より多い部屋にはベッドの共有を注記する()
    {
        var spec = new RoomSpec(2, "スーペリアルーム", 1, 140, 14m, "1～2名");

        Assert.Equal("2 名で幅 140cm のベッド 1 台を共有する（広さ 14㎡）。", ApaHotelTools.RoomNote(spec.Name, spec, 2));
    }

    [Fact]
    public void ベッドが人数分ある部屋には注記しない()
    {
        var spec = new RoomSpec(7, "ツイン", 2, 113, 17m, "1～2名");

        Assert.Null(ApaHotelTools.RoomNote(spec.Name, spec, 2));
    }

    [Theory]
    // なんば心斎橋東はシングル 2 室、上越妙高の本館はツイン 2 室をつないでいる
    [InlineData("【シングル×シングル】コネクトツインルーム22㎡　2名利用　禁煙室")]
    [InlineData("本館コネクトルーム")]
    public void コネクトルームは部屋の組み合わせを断定しない(string name)
    {
        var spec = new RoomSpec(8, name, 2, 140, 22m, "2～2名");

        var note = ApaHotelTools.RoomNote(name, spec, 2);

        Assert.NotNull(note);
        Assert.Contains("つないだ", note);
        Assert.DoesNotContain("シングル 2 部屋", note);
    }

    [Fact]
    public void コネクトルームでも人数がベッド数より多ければベッドの共有を注記する()
    {
        var spec = new RoomSpec(9, "コネクトルーム", 1, 140, 22m, "1～3名");

        var note = ApaHotelTools.RoomNote(spec.Name, spec, 3);

        Assert.NotNull(note);
        Assert.Contains("つないだ", note);
        Assert.Contains("3 名で幅 140cm のベッド 1 台を共有する", note);
    }
}
