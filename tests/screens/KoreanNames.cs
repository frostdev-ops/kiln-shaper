namespace KilnShaper.Tests.ScreenPictures;

/// <summary>Korean for the made-up materials, objects and chests in the pictures, where the game would give its own names. Nobody
/// looked these up in the game: they are only here so a Korean picture shows Korean words of an ordinary length.</summary>
internal static class KoreanNames
{
    public static string Of(string english) => Names.GetValueOrDefault(english, english);

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["Stone"] = "돌", ["Dirt"] = "흙", ["Desert Sand"] = "사막 모래", ["Snow"] = "눈", ["Clay"] = "점토", ["Rubble"] = "돌무더기",
        ["Ancient Land Stone"] = "고대 땅의 돌", ["Grass"] = "풀", ["Mud"] = "진흙", ["Salt"] = "소금", ["Volcanic Stone"] = "화산암", ["Gravel"] = "자갈",
        ["Rough Wood Block"] = "거친 나무 블록", ["Refined Wood Block"] = "다듬은 나무 블록", ["Castle Stone Block"] = "성벽 돌 블록",
        ["Cobblestone Block"] = "조약돌 블록", ["Flintstone Block"] = "부싯돌 블록", ["Clay Brick Block"] = "점토 벽돌 블록",
        ["Plastered Wall Block"] = "회반죽 벽 블록", ["Thatched Roof Block"] = "초가지붕 블록", ["Fired Brick Block"] = "구운 벽돌 블록",
        ["Dark Tile Roof Block"] = "어두운 기와지붕 블록", ["Marble Block"] = "대리석 블록", ["Desert Stone Block"] = "사막 돌 블록",
        ["Wooden Chair"] = "나무 의자", ["Medieval wooden chair"] = "중세풍 나무 의자", ["Wooden Table"] = "나무 탁자", ["Small Bookshelf"] = "작은 책장", ["Candle Holder"] = "촛대", ["Standing Torch"] = "세워 두는 횃불",
        ["Rug with a Border"] = "테두리 있는 양탄자", ["Barrel"] = "나무통", ["Crate"] = "나무 상자", ["Tall Wardrobe"] = "높은 옷장", ["Fireplace"] = "벽난로",
        ["Hanging Lantern"] = "걸이형 등불", ["Flower Pot"] = "화분", ["Weapon Rack"] = "무기 거치대", ["Banner of the Flame"] = "불꽃의 깃발",
        ["Wall Shelf with Books"] = "책이 있는 벽 선반", ["Garden Bench"] = "정원 벤치", ["Stone Well"] = "돌 우물", ["Market Stall"] = "시장 가판대",
        ["Hay Bale"] = "건초 더미", ["Anvil"] = "모루", ["Loom"] = "베틀", ["Pottery Wheel"] = "물레", ["Wooden Fence"] = "나무 울타리", ["Iron Gate"] = "철문",
        ["Street Lamp"] = "가로등", ["Fountain"] = "분수", ["Statue of a Knight"] = "기사 조각상", ["Bird House"] = "새집", ["Scarecrow"] = "허수아비",
        ["Beehive"] = "벌통", ["Cooking Pot"] = "요리용 솥", ["Bunk Bed"] = "이층 침대",
        ["Furniture"] = "가구", ["Lights"] = "조명", ["Storage"] = "보관", ["Garden"] = "정원", ["Workshop"] = "작업장", ["Decoration"] = "장식",
        ["Wooden Chest"] = "나무 상자", ["Iron-bound Chest"] = "쇠테 상자", ["Golden Chest"] = "황금 상자", ["Small Coffer"] = "작은 보관함", ["Old Crate"] = "낡은 상자",
        ["Treasure of the Elixir Well"] = "엘릭서 우물의 보물", ["Burlap Sack"] = "삼베 자루", ["Stone Sarcophagus"] = "석관",
        ["Supplies"] = "보급품", ["Provisions"] = "식량", ["Weapons"] = "무기", ["Equipment"] = "장비", ["Mage's Hoard"] = "마법사의 보물", ["Farmer's Seeds"] = "농부의 씨앗",
    };
}
