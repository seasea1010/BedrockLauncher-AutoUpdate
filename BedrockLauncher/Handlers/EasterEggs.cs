using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;
using Newtonsoft.Json;
using IOPath = System.IO.Path;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// 188 hidden Easter eggs: keywords, key sequences, dates, times,
    /// weekdays, launch milestones, window operations and meta milestones.
    /// Discovery state is mirrored to data/eastereggs.json (next to
    /// settings.json, travels with a portable folder) and to
    /// %LocalAppData%\BedrockLauncher\eastereggs.json (survives a
    /// reinstall into a fresh folder). Loads merge both copies.
    /// Everything here is best-effort: a broken state file or a failed
    /// effect must never take the launcher down.
    /// </summary>
    public static class EasterEggs
    {
        private enum EggTrigger
        {
            Keyword,
            KeySequence,
            Date,
            TimeOfDay,
            Weekday,
            LaunchCount,
            WindowOp,
            Meta
        }

        private sealed class Egg
        {
            public readonly string Id;
            public readonly EggTrigger Trigger;
            public readonly string Key;
            public readonly string NameJa;
            public readonly string NameEn;
            public readonly string HintJa;
            public readonly string HintEn;
            public readonly string MessageJa;
            public readonly string MessageEn;

            public Egg(string id, EggTrigger trigger, string key,
                       string nameJa, string nameEn,
                       string hintJa, string hintEn,
                       string messageJa, string messageEn)
            {
                Id = id;
                Trigger = trigger;
                Key = key;
                NameJa = nameJa;
                NameEn = nameEn;
                HintJa = hintJa;
                HintEn = hintEn;
                MessageJa = messageJa;
                MessageEn = messageEn;
            }
        }

        private static readonly Egg[] Eggs =
        {
            new Egg("kw-creeper", EggTrigger.Keyword, "creeper", "クリーパー接近中", "Creeper Approaching", "爆発しそうな緑のあいつ", "The green exploding guy", "シー…ドカーン！でもランチャーは無事だよ", "Ssss... boom! The launcher survived."),
            new Egg("kw-diamond", EggTrigger.Keyword, "diamond", "ダイヤ発見", "Diamonds!", "地下深くで光る青い石", "The shiny blue gem deep underground", "ダイヤだ！掘り当てたね", "Diamonds! You struck it rich."),
            new Egg("kw-nether", EggTrigger.Keyword, "nether", "ネザーへようこそ", "Welcome to the Nether", "暑い次元の名前", "Name of the hot dimension", "溶岩に落ちないでね", "Mind the lava."),
            new Egg("kw-ender", EggTrigger.Keyword, "ender", "エンダー", "Ender", "目を合わせちゃダメなやつ", "Don't look it in the eyes", "エンダーマンがこっち見てる…", "An Enderman is staring at you..."),
            new Egg("kw-herobrine", EggTrigger.Keyword, "herobrine", "ヒーローブライン", "Herobrine", "都市伝説の白い目", "The white-eyed urban legend", "…今、誰かいた？", "...was someone just there?"),
            new Egg("kw-seasea", EggTrigger.Keyword, "seasea", "せあ本人", "Seasea", "このランチャーの持ち主", "The owner of this launcher", "せあ、今日もよろしくね", "Hey seasea, good to see you."),
            new Egg("kw-muse", EggTrigger.Keyword, "muse", "Muse", "Muse", "いつも手伝ってる相棒", "Your ever-helpful partner", "呼んだ？Museだよ", "You called? Muse here."),
            new Egg("kw-lumo", EggTrigger.Keyword, "lumo", "Lumo", "Lumo", "せあのブラウザ", "Seasea's browser", "Lumoもよろしくね", "Say hi to Lumo too."),
            new Egg("kw-tiefox", EggTrigger.Keyword, "tiefox", "TieFox", "TieFox", "盾キツネのブラウザ", "The shield-fox browser", "TieFox、盾を構えた", "TieFox raises its shield."),
            new Egg("kw-bedrock", EggTrigger.Keyword, "bedrock", "岩盤", "Bedrock", "壊せない最下層", "The unbreakable bottom layer", "岩盤は壊せないけど、これは見つけたね", "Bedrock can't be broken, but you found this."),
            new Egg("kw-java", EggTrigger.Keyword, "java", "Java版", "Java Edition", "もう一つのマイクラ", "The other Minecraft", "Java版もいいよね", "Java Edition is great too."),
            new Egg("kw-australia", EggTrigger.Keyword, "australia", "オーストラリア", "Australia", "南半球の国", "The land down under", "世界がひっくり返った！", "The world flipped upside down!"),
            new Egg("kw-party", EggTrigger.Keyword, "party", "パーティー", "Party", "お祝いといえば", "Time to celebrate", "パーティー開始！", "Party time!"),
            new Egg("kw-music", EggTrigger.Keyword, "music", "音楽", "Music", "音を鳴らす言葉", "A word that makes sound", "♪ メロディをどうぞ", "A little melody for you."),
            new Egg("kw-rainbow", EggTrigger.Keyword, "rainbow", "虹", "Rainbow", "雨上がりの七色", "Seven colors after rain", "虹色に染まったよ", "Painted in rainbow colors."),
            new Egg("kw-gravity", EggTrigger.Keyword, "gravity", "重力", "Gravity", "りんごが落ちる理由", "Why apples fall", "重力が強くなった！", "Gravity intensifies!"),
            new Egg("kw-ghost", EggTrigger.Keyword, "ghost", "ゴースト", "Ghost", "透ける存在", "Something see-through", "ランチャーが透けてる…", "The launcher is fading..."),
            new Egg("kw-spin", EggTrigger.Keyword, "spin", "回転", "Spin", "ぐるっと一回転", "Round and round", "ぐるぐる〜", "Wheee, spinning!"),
            new Egg("kw-disco", EggTrigger.Keyword, "disco", "ディスコ", "Disco", "ミラーボールの下で", "Under the mirror ball", "ディスコタイム！", "Disco time!"),
            new Egg("kw-42", EggTrigger.Keyword, "42", "42", "42", "生命、宇宙、その他すべての答え", "Answer to life, the universe, everything", "答えは42。質問は不明", "The answer is 42. The question is unknown."),
            new Egg("kw-777", EggTrigger.Keyword, "777", "777", "777", "スロットの大当たり", "Jackpot", "大当たり！777！", "Jackpot! 777!"),
            new Egg("kw-88", EggTrigger.Keyword, "88", "88", "88", "昔の総数", "The old total", "88！昔は全部で88個だったよ", "88! There used to be 88 in total."),
            new Egg("kw-1010", EggTrigger.Keyword, "1010", "1010", "1010", "せあの数字その1", "Seasea's number, part 1", "1010、いい数字だね", "1010, a fine number."),
            new Egg("kw-1019", EggTrigger.Keyword, "1019", "1019", "1019", "せあの数字その2", "Seasea's number, part 2", "1019も忘れてないよ", "1019, not forgotten."),
            new Egg("kw-notch", EggTrigger.Keyword, "notch", "Notch", "Notch", "マイクラの生みの親", "Creator of Minecraft", "Notchに感謝", "Thanks, Notch."),
            new Egg("kw-steve", EggTrigger.Keyword, "steve", "スティーブ", "Steve", "デフォルトの主人公", "The default hero", "スティーブ、参上", "Steve has arrived."),
            new Egg("kw-alex", EggTrigger.Keyword, "alex", "アレックス", "Alex", "もう一人の主人公", "The other hero", "アレックス、参上", "Alex has arrived."),
            new Egg("kw-axolotl", EggTrigger.Keyword, "axolotl", "ウーパールーパー", "Axolotl", "水中のかわいいやつ", "The cute water buddy", "ウーパールーパー、かわいい", "Axolotls are adorable."),
            new Egg("kw-warden", EggTrigger.Keyword, "warden", "ウォーデン", "Warden", "音で獲物を探す番人", "The guardian that hunts by sound", "静かに…ウォーデンがいる", "Quiet... the Warden is near."),
            new Egg("kw-totem", EggTrigger.Keyword, "totem", "不死のトーテム", "Totem of Undying", "命を救うお守り", "The life-saving charm", "トーテムが命を救った！", "The totem saved your life!"),
            new Egg("kw-cake", EggTrigger.Keyword, "cake", "ケーキ", "Cake", "嘘かもしれない甘いもの", "The maybe-lie dessert", "ケーキは嘘じゃないよ", "The cake is not a lie."),
            new Egg("kw-piglin", EggTrigger.Keyword, "piglin", "ピグリン", "Piglin", "金が大好き", "Loves gold", "金をくれたら取引するよ", "Gold for a trade?"),
            new Egg("seq-konami", EggTrigger.KeySequence, "konami", "コナミコマンド", "Konami Code", "上上下下左右左右BA", "Up Up Down Down Left Right Left Right B A", "コナミコマンド成功！虹色だよ", "Konami code accepted! Rainbow mode."),
            new Egg("seq-konami-rev", EggTrigger.KeySequence, "konami-rev", "逆コナミ", "Reverse Konami", "コナミを逆向きに", "The Konami code backwards", "逆向きでも通じた！", "Backwards works too!"),
            new Egg("seq-wiggle", EggTrigger.KeySequence, "wiggle", "左右ゆらゆら", "Wiggle", "左右左右左右", "Left Right Left Right Left Right", "ゆらゆら〜", "Wiggle wiggle."),
            new Egg("seq-space", EggTrigger.KeySequence, "space-spam", "スペース連打", "Space Spam", "スペースを10回素早く", "Mash space 10 times", "スペース連打、すごい指だね", "Impressive finger work."),
            new Egg("seq-esc", EggTrigger.KeySequence, "esc-triple", "エスケープ三連", "Triple Escape", "Escを3回素早く", "Press Esc 3 times fast", "逃げ切った！", "You escaped!"),
            new Egg("seq-shift", EggTrigger.KeySequence, "shift-five", "シフト五連", "Shift x5", "Shiftを5回", "Press Shift 5 times", "固定キーじゃないよ", "Not sticky keys."),
            new Egg("seq-list", EggTrigger.KeySequence, "ctrl-shift-e", "卵リスト", "Egg List", "Ctrl+Shift+E", "Ctrl+Shift+E", "一覧を開いたね。全部集められるかな", "The list is open. Can you get them all?"),
            new Egg("seq-88key", EggTrigger.KeySequence, "ctrl-shift-8", "88ショートカット", "88 Shortcut", "Ctrl+Shift+8", "Ctrl+Shift+8", "88のショートカットだよ", "The 88 shortcut."),
            new Egg("date-newyear", EggTrigger.Date, "01-01", "あけおめ", "Happy New Year", "1月1日", "January 1", "あけましておめでとう！今年もよろしく", "Happy New Year!"),
            new Egg("date-valentine", EggTrigger.Date, "02-14", "バレンタイン", "Valentine", "2月14日", "February 14", "チョコの代わりに卵をどうぞ", "An egg instead of chocolate."),
            new Egg("date-pi", EggTrigger.Date, "03-14", "円周率の日", "Pi Day", "3月14日", "March 14", "3.1415926535…", "3.1415926535..."),
            new Egg("date-aprilfool", EggTrigger.Date, "04-01", "エイプリルフール", "April Fools", "4月1日", "April 1", "この卵は嘘…じゃないよ", "This egg is not a lie."),
            new Egg("date-minecraft", EggTrigger.Date, "05-17", "マイクラ記念日", "Minecraft Anniversary", "5月17日、マイクラ発売記念", "May 17, Minecraft release", "マイクラ記念日おめでとう！", "Happy Minecraft anniversary!"),
            new Egg("date-tanabata", EggTrigger.Date, "07-07", "七夕", "Tanabata", "7月7日", "July 7", "願い事、叶いますように", "May your wish come true."),
            new Egg("date-88day", EggTrigger.Date, "08-08", "88の日", "88 Day", "8月8日", "August 8", "8月8日、88の日だよ", "August 8, the day of 88."),
            new Egg("date-99", EggTrigger.Date, "09-09", "99の日", "99 Day", "9月9日", "September 9", "9が並んだね", "Nines everywhere."),
            new Egg("date-1010day", EggTrigger.Date, "10-10", "1010の日", "1010 Day", "10月10日", "October 10", "10月10日、せあの日だね", "October 10, seasea day."),
            new Egg("date-1019day", EggTrigger.Date, "10-19", "1019の日", "1019 Day", "10月19日", "October 19", "10月19日もせあの日", "October 19 is also seasea day."),
            new Egg("date-halloween", EggTrigger.Date, "10-31", "ハロウィン", "Halloween", "10月31日", "October 31", "トリック・オア・トリート！", "Trick or treat!"),
            new Egg("date-1111", EggTrigger.Date, "11-11", "ポッキーの日", "1111 Day", "11月11日", "November 11", "1が4つ並んだ", "Four ones in a row."),
            new Egg("date-xmaseve", EggTrigger.Date, "12-24", "クリスマスイブ", "Christmas Eve", "12月24日", "December 24", "メリークリスマスイブ！", "Merry Christmas Eve!"),
            new Egg("date-xmas", EggTrigger.Date, "12-25", "クリスマス", "Christmas", "12月25日", "December 25", "メリークリスマス！プレゼントは卵", "Merry Christmas! Your present is an egg."),
            new Egg("date-newyeareve", EggTrigger.Date, "12-31", "大晦日", "New Year's Eve", "12月31日", "December 31", "今年もお疲れさま", "Thanks for this year."),
            new Egg("date-leap", EggTrigger.Date, "02-29", "うるう日", "Leap Day", "4年に1度の日", "Once every 4 years", "うるう日、レアだね", "Leap day, rare find."),
            new Egg("time-midnight", EggTrigger.TimeOfDay, "00:00", "真夜中", "Midnight", "0時ちょうど", "Exactly midnight", "真夜中だね、夜更かしさん", "Midnight, night owl."),
            new Egg("time-333", EggTrigger.TimeOfDay, "03:33", "3時33分", "3:33", "3が並ぶ時刻", "All threes", "3:33、ぞろ目だね", "3:33, matching digits."),
            new Egg("time-444", EggTrigger.TimeOfDay, "04:44", "4時44分", "4:44", "4が並ぶ時刻", "All fours", "4:44、不吉じゃないよ", "4:44, not unlucky here."),
            new Egg("time-707", EggTrigger.TimeOfDay, "07:07", "7時7分", "7:07", "朝のラッキーセブン", "Morning lucky sevens", "7:07、おはよう", "7:07, good morning."),
            new Egg("time-1111", EggTrigger.TimeOfDay, "11:11", "11時11分", "11:11", "1が4つの時刻", "Four ones", "11:11、願い事しよう", "11:11, make a wish."),
            new Egg("time-1234", EggTrigger.TimeOfDay, "12:34", "12時34分", "12:34", "連番の時刻", "Sequential time", "12:34、きれいな連番", "12:34, nice sequence."),
            new Egg("time-2222", EggTrigger.TimeOfDay, "22:22", "22時22分", "22:22", "2が4つの時刻", "Four twos", "22:22、にゃんにゃん", "22:22, meow meow."),
            new Egg("time-2359", EggTrigger.TimeOfDay, "23:59", "23時59分", "23:59", "1日の終わり際", "End of the day", "23:59、今日もお疲れさま", "23:59, day well done."),
            new Egg("day-monday", EggTrigger.Weekday, "Monday", "月曜日", "Monday", "週の始まり", "Start of the week", "月曜だね、今週もがんばろ", "Monday, let's do this week."),
            new Egg("day-friday", EggTrigger.Weekday, "Friday", "金曜日", "Friday", "週末前夜", "Before the weekend", "金曜だ！あと少し", "Friday! Almost weekend."),
            new Egg("day-saturday", EggTrigger.Weekday, "Saturday", "土曜日", "Saturday", "休みの日", "Day off", "土曜はゆっくりマイクラだね", "Saturday is for Minecraft."),
            new Egg("day-sunday", EggTrigger.Weekday, "Sunday", "日曜日", "Sunday", "休みの終わり", "End of the weekend", "日曜の夜、明日からまた…", "Sunday night, tomorrow again..."),
            new Egg("launch-1", EggTrigger.LaunchCount, "1", "初起動", "First Launch", "初めて起動", "Launch for the first time", "ようこそ！卵は188個隠れてるよ", "Welcome! 188 eggs are hidden."),
            new Egg("launch-2", EggTrigger.LaunchCount, "2", "2回目", "Second Launch", "2回起動", "Launch twice", "おかえり！", "Welcome back!"),
            new Egg("launch-5", EggTrigger.LaunchCount, "5", "5回起動", "5 Launches", "5回起動", "Launch 5 times", "5回目、慣れてきたね", "5 launches, getting comfy."),
            new Egg("launch-10", EggTrigger.LaunchCount, "10", "10回起動", "10 Launches", "10回起動", "Launch 10 times", "10回達成！", "10 launches!"),
            new Egg("launch-25", EggTrigger.LaunchCount, "25", "25回起動", "25 Launches", "25回起動", "Launch 25 times", "25回、常連だね", "25 launches, a regular."),
            new Egg("launch-50", EggTrigger.LaunchCount, "50", "50回起動", "50 Launches", "50回起動", "Launch 50 times", "50回！すごい", "50 launches! Amazing."),
            new Egg("launch-88", EggTrigger.LaunchCount, "88", "88回起動", "88 Launches", "88回起動", "Launch 88 times", "88回起動！昔の卵の数と同じ", "88 launches, same as the old egg count."),
            new Egg("launch-100", EggTrigger.LaunchCount, "100", "100回起動", "100 Launches", "100回起動", "Launch 100 times", "100回！ありがとう", "100 launches! Thank you."),
            new Egg("win-minimize", EggTrigger.WindowOp, "minimize-restore", "おかえりウィンドウ", "Welcome Back Window", "最小化して戻す", "Minimize and restore", "おかえり！待ってたよ", "Welcome back, we waited."),
            new Egg("win-maximize", EggTrigger.WindowOp, "maximize", "最大化", "Maximized", "ウィンドウを最大化", "Maximize the window", "でっかくなった！", "So big now!"),
            new Egg("win-restore", EggTrigger.WindowOp, "restore-down", "元に戻す", "Restored Down", "最大化から戻す", "Restore from maximized", "元のサイズに戻ったね", "Back to normal size."),
            new Egg("win-tiny", EggTrigger.WindowOp, "tiny", "ちっちゃい", "Tiny Window", "最小サイズまで小さくする", "Shrink to the minimum size", "ちっちゃい！かわいい", "So tiny, cute."),
            new Egg("win-huge", EggTrigger.WindowOp, "huge", "でっかい", "Huge Window", "画面いっぱいに広げる", "Stretch across the screen", "画面いっぱいだ！", "Full screen energy!"),
            new Egg("win-resize", EggTrigger.WindowOp, "resize-10", "リサイズ職人", "Resize Pro", "10回サイズ変更", "Resize 10 times", "サイズ調整にこだわるね", "Picky about size, huh."),
            new Egg("win-idle", EggTrigger.WindowOp, "idle-5min", "放置検出", "Idle Detected", "5分放置", "Idle for 5 minutes", "5分放置…寝てる？", "Idle 5 minutes... asleep?"),
            new Egg("win-corner", EggTrigger.WindowOp, "corner", "隅っこ", "Corner", "左上の隅へ移動", "Move to top-left corner", "隅っこに追いやられた", "Banished to the corner."),
            new Egg("meta-10", EggTrigger.Meta, "10", "卵ハンター", "Egg Hunter", "10個発見", "Find 10 eggs", "10個発見、いいペース", "10 found, nice pace."),
            new Egg("meta-44", EggTrigger.Meta, "44", "44個達成", "44 Found", "44個発見", "Find 44 eggs", "44個発見、いいペース", "44 found, nice pace."),
            new Egg("meta-80", EggTrigger.Meta, "80", "あと少し", "Almost There", "80個発見", "Find 80 eggs", "80個！ゴールが見えた", "80 found, finish line in sight."),
            new Egg("meta-88", EggTrigger.Meta, "188", "コンプリート", "Complete", "188個全部", "Find all 188", "全部見つけた！本当にすごい", "You found them all! Incredible."),
            new Egg("kw-zombie", EggTrigger.Keyword, "zombie", "ゾンビ", "Zombie", "夜にうめくあいつ", "It groans at night", "うぅ…ゾンビだ", "Ugh... a zombie."),
            new Egg("kw-skeleton", EggTrigger.Keyword, "skeleton", "スケルトン", "Skeleton", "弓を持つ骨", "The bony archer", "カラカラ、矢が飛んでくる", "Rattle rattle, arrows incoming."),
            new Egg("kw-spider", EggTrigger.Keyword, "spider", "クモ", "Spider", "壁を登る八本足", "Eight legs, climbs walls", "クモが壁を登ってる", "A spider is climbing the wall."),
            new Egg("kw-villager", EggTrigger.Keyword, "villager", "村人", "Villager", "取引してくれる人", "Trades with you", "フンッ（取引しよう）", "Hmm (let's trade)."),
            new Egg("kw-golem", EggTrigger.Keyword, "golem", "アイアンゴーレム", "Iron Golem", "村の守り手", "Protector of the village", "ゴーレムが村を守ってる", "The golem guards the village."),
            new Egg("kw-slime", EggTrigger.Keyword, "slime", "スライム", "Slime", "跳ねる緑の塊", "Bouncy green cube", "ぽよんぽよん", "Boing, boing."),
            new Egg("kw-blaze", EggTrigger.Keyword, "blaze", "ブレイズ", "Blaze", "ネザーの炎の棒", "Flaming rods of the Nether", "ブレイズロッドが欲しい", "I want a blaze rod."),
            new Egg("kw-ghast", EggTrigger.Keyword, "ghast", "ガスト", "Ghast", "泣きながら火の玉", "Cries and shoots fireballs", "ガストの泣き声が聞こえる", "You hear a ghast crying."),
            new Egg("kw-shulker", EggTrigger.Keyword, "shulker", "シュルカー", "Shulker", "箱から顔を出すやつ", "Pops out of a box", "浮遊しちゃう", "Now you're floating."),
            new Egg("kw-allay", EggTrigger.Keyword, "allay", "アレイ", "Allay", "アイテムを運ぶ妖精", "The item-carrying fairy", "アレイがついてくる", "An allay follows you."),
            new Egg("kw-armadillo", EggTrigger.Keyword, "armadillo", "アルマジロ", "Armadillo", "丸まる装甲動物", "The armored roller", "アルマジロ、丸まった", "The armadillo curled up."),
            new Egg("kw-breeze", EggTrigger.Keyword, "breeze", "ブリーズ", "Breeze", "風を操る試練の敵", "Windy trial foe", "風が吹き抜けた", "A breeze blew through."),
            new Egg("kw-camel", EggTrigger.Keyword, "camel", "ラクダ", "Camel", "砂漠の乗り物", "Desert mount", "ラクダに乗って出発", "Riding off on a camel."),
            new Egg("kw-frog", EggTrigger.Keyword, "frog", "カエル", "Frog", "ぴょんぴょん跳ねる", "Hops around", "カエルが跳んだ", "The frog hopped."),
            new Egg("kw-goat", EggTrigger.Keyword, "goat", "ヤギ", "Goat", "突進してくる角", "It charges with horns", "ヤギに吹っ飛ばされた", "Headbutted by a goat."),
            new Egg("kw-llama", EggTrigger.Keyword, "llama", "ラマ", "Llama", "唾を吐くキャラバン", "Spitting caravan buddy", "ラマがこっち見てる", "The llama stares at you."),
            new Egg("kw-panda", EggTrigger.Keyword, "panda", "パンダ", "Panda", "竹が大好き", "Loves bamboo", "パンダ、かわいい", "Pandas are cute."),
            new Egg("kw-parrot", EggTrigger.Keyword, "parrot", "オウム", "Parrot", "肩に乗る鳥", "Bird on your shoulder", "オウムが真似してる", "The parrot mimics you."),
            new Egg("kw-turtle", EggTrigger.Keyword, "turtle", "カメ", "Turtle", "甲羅の海の住人", "Shelled sea dweller", "カメが泳いでる", "A turtle swims by."),
            new Egg("kw-snow", EggTrigger.Keyword, "snow", "雪", "Snow", "空から降る白いもの", "White stuff from the sky", "雪が降ってきた", "Snow is falling."),
            new Egg("kw-fireworks", EggTrigger.Keyword, "fireworks", "花火", "Fireworks", "夜空に咲く光", "Lights blooming in the night sky", "花火、きれいだね", "Fireworks, beautiful."),
            new Egg("kw-mirror", EggTrigger.Keyword, "mirror", "鏡", "Mirror", "左右が反転するもの", "Flips left and right", "鏡の世界だ", "Mirror world."),
            new Egg("kw-phantom", EggTrigger.Keyword, "phantom", "ファントム", "Phantom", "寝不足の夜に来る", "Comes when you skip sleep", "寝てないと来るよ", "Sleep, or it comes."),
            new Egg("kw-pillager", EggTrigger.Keyword, "pillager", "ピリジャー", "Pillager", "クロスボウの略奪者", "Crossbow raider", "ピリジャーの襲撃だ", "Pillager raid!"),
            new Egg("kw-netherite", EggTrigger.Keyword, "netherite", "ネザライト", "Netherite", "最強の素材", "The strongest material", "ネザライト装備、完成", "Full netherite gear."),
            new Egg("kw-elytra", EggTrigger.Keyword, "elytra", "エリトラ", "Elytra", "空を飛ぶ翼", "Wings for the sky", "エリトラで大空へ", "Soaring with elytra."),
            new Egg("kw-trident", EggTrigger.Keyword, "trident", "トライデント", "Trident", "海の三叉槍", "Trident of the sea", "トライデント、投げた", "Trident thrown."),
            new Egg("kw-obsidian", EggTrigger.Keyword, "obsidian", "黒曜石", "Obsidian", "爆発に耐える黒い石", "Blast-proof black stone", "黒曜石は硬いね", "Obsidian is tough."),
            new Egg("kw-redstone", EggTrigger.Keyword, "redstone", "レッドストーン", "Redstone", "回路の粉", "Circuit dust", "回路が動いた", "The circuit works."),
            new Egg("kw-emerald", EggTrigger.Keyword, "emerald", "エメラルド", "Emerald", "村人との通貨", "Villager currency", "エメラルドで取引だ", "Trading with emeralds."),
            new Egg("kw-amethyst", EggTrigger.Keyword, "amethyst", "アメジスト", "Amethyst", "紫の結晶", "Purple crystal", "アメジストの音がする", "Amethyst chimes."),
            new Egg("kw-beacon", EggTrigger.Keyword, "beacon", "ビーコン", "Beacon", "光の柱", "Pillar of light", "ビーコンの光が見える", "The beacon beam shines."),
            new Egg("kw-zoom", EggTrigger.Keyword, "zoom", "ズーム", "Zoom", "大きく見せる言葉", "Makes things bigger", "ぐっと近づいた", "Zoomed right in."),
            new Egg("kw-potion", EggTrigger.Keyword, "potion", "ポーション", "Potion", "瓶入りの効果", "Bottled effect", "ポーションを飲んだ", "You drank a potion."),
            new Egg("kw-shield", EggTrigger.Keyword, "shield", "盾", "Shield", "攻撃を防ぐ板", "Blocks attacks", "盾で防いだ", "Blocked with a shield."),
            new Egg("kw-shake", EggTrigger.Keyword, "shake", "シェイク", "Shake", "揺れる言葉", "A word that shakes", "揺れてる揺れてる", "Shake shake."),
            new Egg("kw-desert", EggTrigger.Keyword, "desert", "砂漠", "Desert", "サボテンと砂の地", "Sand and cacti", "砂漠は暑いね", "The desert is hot."),
            new Egg("kw-jungle", EggTrigger.Keyword, "jungle", "ジャングル", "Jungle", "巨大な木の森", "Forest of giant trees", "ジャングル探検だ", "Jungle expedition."),
            new Egg("kw-savanna", EggTrigger.Keyword, "savanna", "サバンナ", "Savanna", "アカシアの草原", "Acacia plains", "サバンナの夕日", "Savanna sunset."),
            new Egg("kw-taiga", EggTrigger.Keyword, "taiga", "タイガ", "Taiga", "針葉樹の森", "Conifer forest", "タイガは涼しい", "The taiga is cool."),
            new Egg("kw-sparkle", EggTrigger.Keyword, "sparkle", "きらきら", "Sparkle", "光る言葉", "A glittering word", "きらきらしてる", "Sparkling."),
            new Egg("kw-badlands", EggTrigger.Keyword, "badlands", "荒野", "Badlands", "テラコッタの峡谷", "Terracotta canyons", "荒野の色がきれい", "Badlands colors are pretty."),
            new Egg("kw-mooshroom", EggTrigger.Keyword, "mooshroom", "ムーシュルーム", "Mooshroom", "キノコの牛", "Mushroom cow", "ムーシュルームだ", "A mooshroom!"),
            new Egg("kw-gamemode", EggTrigger.Keyword, "gamemode", "ゲームモード", "Gamemode", "/gamemode の言葉", "The /gamemode word", "クリエイティブに切り替えた気分", "Feels like creative mode."),
            new Egg("kw-teleport", EggTrigger.Keyword, "teleport", "テレポート", "Teleport", "瞬間移動のコマンド", "Instant travel command", "テレポート完了", "Teleport complete."),
            new Egg("kw-188", EggTrigger.Keyword, "188", "188", "188", "新しい卵の総数", "The new total of eggs", "188！全部で188個あるよ", "188! There are 188 in total."),
            new Egg("kw-seed", EggTrigger.Keyword, "seed", "シード値", "Seed", "ワールドの種", "The world seed", "いいシード値だといいね", "Hope it's a good seed."),
            new Egg("kw-404", EggTrigger.Keyword, "404", "404", "404", "見つからない番号", "The not-found number", "404、卵は見つかったけどね", "404, but the egg was found."),
            new Egg("seq-ctrl-shift-9", EggTrigger.KeySequence, "ctrl-shift-9", "9のショートカット", "9 Shortcut", "Ctrl+Shift+9", "Ctrl+Shift+9", "9のショートカットだよ", "The 9 shortcut."),
            new Egg("seq-ctrl-shift-1", EggTrigger.KeySequence, "ctrl-shift-1", "1のショートカット", "1 Shortcut", "Ctrl+Shift+1", "Ctrl+Shift+1", "1のショートカットだよ", "The 1 shortcut."),
            new Egg("seq-enter-five", EggTrigger.KeySequence, "enter-five", "エンター五連", "Enter x5", "Enterを5回素早く（入力欄の外で）", "Press Enter 5 times fast (outside text fields)", "エンター連打、決定力があるね", "Enter mashing, decisive."),
            new Egg("seq-wasd", EggTrigger.KeySequence, "wasd", "WASD移動", "WASD", "W A S D の順に", "W, A, S, D in order", "WASD、ゲーマーの基本だね", "WASD, gamer basics."),
            new Egg("seq-arrows-circle", EggTrigger.KeySequence, "arrows-circle", "矢印ぐるぐる", "Arrow Circle", "上右下左を2周", "Up Right Down Left, twice", "矢印で円を描いた", "You drew a circle with arrows."),
            new Egg("seq-home-end", EggTrigger.KeySequence, "home-end", "ホームとエンド", "Home and End", "Home End Home End", "Home End Home End", "行ったり来たり", "Back and forth."),
            new Egg("seq-page-keys", EggTrigger.KeySequence, "page-keys", "ページ送り", "Page Keys", "PageUp PageDownを2回ずつ", "PageUp PageDown twice", "ページをめくった", "Flipping pages."),
            new Egg("seq-f9-triple", EggTrigger.KeySequence, "f9-triple", "F9三連", "Triple F9", "F9を3回素早く", "Press F9 3 times fast", "F9連打だね", "F9 mashing."),
            new Egg("date-setsubun", EggTrigger.Date, "02-03", "節分", "Setsubun", "2月3日", "02-03", "鬼は外、福は内", "Demons out, luck in."),
            new Egg("date-hinamatsuri", EggTrigger.Date, "03-03", "ひな祭り", "Hinamatsuri", "3月3日", "03-03", "ひな祭りだね", "It's Hinamatsuri."),
            new Egg("date-earthday", EggTrigger.Date, "04-22", "アースデイ", "Earth Day", "4月22日", "04-22", "地球の日だね", "Earth Day."),
            new Egg("date-greenery", EggTrigger.Date, "05-04", "みどりの日", "Greenery Day", "5月4日", "05-04", "みどりの日、自然に感謝", "Greenery Day, thanks nature."),
            new Egg("date-kodomo", EggTrigger.Date, "05-05", "こどもの日", "Children's Day", "5月5日", "05-05", "こいのぼりが泳いでる", "Carp streamers are flying."),
            new Egg("date-66", EggTrigger.Date, "06-06", "66の日", "66 Day", "6月6日", "06-06", "6が並んだね", "Sixes everywhere."),
            new Egg("date-solstice-summer", EggTrigger.Date, "06-21", "夏至", "Summer Solstice", "6月21日", "06-21", "一年で一番昼が長い日", "Longest day of the year."),
            new Egg("date-mountain", EggTrigger.Date, "08-11", "山の日", "Mountain Day", "8月11日", "08-11", "山の日だね、登ろう", "Mountain Day, let's climb."),
            new Egg("date-901", EggTrigger.Date, "09-01", "9月1日", "September 1", "9月1日", "09-01", "9月が始まった", "September begins."),
            new Egg("date-1001", EggTrigger.Date, "10-01", "10月1日", "October 1", "10月1日", "10-01", "10月が始まった", "October begins."),
            new Egg("date-1101", EggTrigger.Date, "11-01", "11月1日", "November 1", "11月1日", "11-01", "11月が始まった", "November begins."),
            new Egg("date-labor", EggTrigger.Date, "11-23", "勤労感謝の日", "Labor Thanksgiving", "11月23日", "11-23", "いつもお疲れさま", "Thanks for your hard work."),
            new Egg("date-1212", EggTrigger.Date, "12-12", "12月12日", "December 12", "12月12日", "12-12", "12が並んだね", "Twelves everywhere."),
            new Egg("date-xmaschest", EggTrigger.Date, "12-26", "クリスマスチェスト", "Christmas Chest", "12月26日", "12-26", "クリスマスチェストが見れる日", "Christmas chests are out today."),
            new Egg("time-0123", EggTrigger.TimeOfDay, "01:23", "1時23分", "1:23", "01:23ちょうど", "Exactly 01:23", "1:23、連番だね", "1:23, nice sequence."),
            new Egg("time-0222", EggTrigger.TimeOfDay, "02:22", "2時22分", "2:22", "02:22ちょうど", "Exactly 02:22", "2:22、にゃんにゃんにゃん", "2:22, meow meow meow."),
            new Egg("time-0314", EggTrigger.TimeOfDay, "03:14", "3時14分", "3:14", "03:14ちょうど", "Exactly 03:14", "3:14、円周率の時刻", "3:14, pi o'clock."),
            new Egg("time-0555", EggTrigger.TimeOfDay, "05:55", "5時55分", "5:55", "05:55ちょうど", "Exactly 05:55", "5:55、ぞろ目だね", "5:55, matching digits."),
            new Egg("time-0606", EggTrigger.TimeOfDay, "06:06", "6時6分", "6:06", "06:06ちょうど", "Exactly 06:06", "6:06、おはよう", "6:06, good morning."),
            new Egg("time-0808", EggTrigger.TimeOfDay, "08:08", "8時8分", "8:08", "08:08ちょうど", "Exactly 08:08", "8:08、88の時刻", "8:08, 88 o'clock."),
            new Egg("time-1010", EggTrigger.TimeOfDay, "10:10", "10時10分", "10:10", "10:10ちょうど", "Exactly 10:10", "10:10、せあの時刻", "10:10, seasea o'clock."),
            new Egg("time-1313", EggTrigger.TimeOfDay, "13:13", "13時13分", "13:13", "13:13ちょうど", "Exactly 13:13", "13:13、ぞろ目だね", "13:13, matching digits."),
            new Egg("time-1515", EggTrigger.TimeOfDay, "15:15", "15時15分", "15:15", "15:15ちょうど", "Exactly 15:15", "15:15、おやつの時間", "15:15, snack time."),
            new Egg("time-2121", EggTrigger.TimeOfDay, "21:21", "21時21分", "21:21", "21:21ちょうど", "Exactly 21:21", "21:21、夜だね", "21:21, night time."),
            new Egg("day-tuesday", EggTrigger.Weekday, "Tuesday", "火曜日", "Tuesday", "週の2日目", "Second day of the week", "火曜だね、まだ序盤", "Tuesday, still early."),
            new Egg("day-wednesday", EggTrigger.Weekday, "Wednesday", "水曜日", "Wednesday", "週の真ん中", "Middle of the week", "水曜、折り返し地点", "Wednesday, halfway point."),
            new Egg("day-thursday", EggTrigger.Weekday, "Thursday", "木曜日", "Thursday", "金曜の前日", "Day before Friday", "木曜、あと少しで週末", "Thursday, weekend soon."),
            new Egg("launch-3", EggTrigger.LaunchCount, "3", "3回起動", "3 Launches", "3回起動", "Launch 3 times", "3回起動！ありがとう", "3 launches! Thank you."),
            new Egg("launch-15", EggTrigger.LaunchCount, "15", "15回起動", "15 Launches", "15回起動", "Launch 15 times", "15回起動！ありがとう", "15 launches! Thank you."),
            new Egg("launch-30", EggTrigger.LaunchCount, "30", "30回起動", "30 Launches", "30回起動", "Launch 30 times", "30回起動！ありがとう", "30 launches! Thank you."),
            new Egg("launch-75", EggTrigger.LaunchCount, "75", "75回起動", "75 Launches", "75回起動", "Launch 75 times", "75回起動！ありがとう", "75 launches! Thank you."),
            new Egg("launch-150", EggTrigger.LaunchCount, "150", "150回起動", "150 Launches", "150回起動", "Launch 150 times", "150回起動！ありがとう", "150 launches! Thank you."),
            new Egg("launch-188", EggTrigger.LaunchCount, "188", "188回起動", "188 Launches", "188回起動", "Launch 188 times", "188回起動！卵の数と同じ", "188 launches, same as the eggs."),
            new Egg("win-corner-tr", EggTrigger.WindowOp, "corner-top-right", "右上の隅", "Top-Right Corner", "右上の隅へ移動", "Move to top-right corner", "右上の隅に追いやられた", "Banished to the top-right corner."),
            new Egg("win-corner-bl", EggTrigger.WindowOp, "corner-bottom-left", "左下の隅", "Bottom-Left Corner", "左下の隅へ移動", "Move to bottom-left corner", "左下の隅に追いやられた", "Banished to the bottom-left corner."),
            new Egg("win-corner-br", EggTrigger.WindowOp, "corner-bottom-right", "右下の隅", "Bottom-Right Corner", "右下の隅へ移動", "Move to bottom-right corner", "右下の隅に追いやられた", "Banished to the bottom-right corner."),
            new Egg("win-idle15", EggTrigger.WindowOp, "idle-15min", "15分放置", "Idle 15 Minutes", "15分放置", "Idle for 15 minutes", "15分放置…本当に寝てる？", "Idle 15 minutes... really asleep?"),
            new Egg("meta-25", EggTrigger.Meta, "25", "25個達成", "25 Found", "25個発見", "Find 25 eggs", "25個発見！すごいペース", "25 found!"),
            new Egg("meta-50", EggTrigger.Meta, "50", "50個達成", "50 Found", "50個発見", "Find 50 eggs", "50個発見！すごいペース", "50 found!"),
            new Egg("meta-94", EggTrigger.Meta, "94", "本当の半分", "True Halfway", "94個発見", "Find 94 eggs", "94個発見！半分きた！あと94個", "94 found! Halfway there!"),
            new Egg("meta-100", EggTrigger.Meta, "100", "100個達成", "100 Found", "100個発見", "Find 100 eggs", "100個発見！ゴールが見えてきた", "100 found!"),
            new Egg("meta-125", EggTrigger.Meta, "125", "125個達成", "125 Found", "125個発見", "Find 125 eggs", "125個発見！ゴールが見えてきた", "125 found!"),
            new Egg("meta-150", EggTrigger.Meta, "150", "150個達成", "150 Found", "150個発見", "Find 150 eggs", "150個発見！ゴールが見えてきた", "150 found!"),
            new Egg("meta-180", EggTrigger.Meta, "180", "あと8個", "8 To Go", "180個発見", "Find 180 eggs", "180個発見！ゴールが見えてきた", "180 found!"),
        };

        public static int TotalCount => Eggs.Length;

        public static int DiscoveredCount => _discovered.Count;

        /// <summary>Raised on the discovering thread after a new egg is
        /// recorded, so open pages (Settings achievements) can refresh.</summary>
        public static event Action AchievementDiscovered;

        /// <summary>Snapshot of one achievement for display pages.</summary>
        public sealed class AchievementInfo
        {
            public string Id { get; internal set; }
            public string NameJa { get; internal set; }
            public string NameEn { get; internal set; }
            public string HintJa { get; internal set; }
            public string HintEn { get; internal set; }
            public string MessageJa { get; internal set; }
            public string MessageEn { get; internal set; }
            public string CategoryJa { get; internal set; }
            public string CategoryEn { get; internal set; }
            public bool IsDiscovered { get; internal set; }
            /// <summary>Null for eggs found before dates were recorded.</summary>
            public DateTime? DiscoveredAtUtc { get; internal set; }
        }

        private static void CategoryNames(EggTrigger trigger,
            out string ja, out string en)
        {
            switch (trigger)
            {
                case EggTrigger.Keyword: ja = "キーワード"; en = "Keywords"; break;
                case EggTrigger.KeySequence: ja = "キー操作"; en = "Key sequences"; break;
                case EggTrigger.Date: ja = "日付"; en = "Dates"; break;
                case EggTrigger.TimeOfDay: ja = "時刻"; en = "Times of day"; break;
                case EggTrigger.Weekday: ja = "曜日"; en = "Weekdays"; break;
                case EggTrigger.LaunchCount: ja = "起動回数"; en = "Launch count"; break;
                case EggTrigger.WindowOp: ja = "ウィンドウ"; en = "Window"; break;
                default: ja = "マイルストーン"; en = "Milestones"; break;
            }
        }

        /// <summary>All achievements in definition order, with the
        /// current discovery state merged in.</summary>
        public static List<AchievementInfo> GetAchievements()
        {
            var list = new List<AchievementInfo>(Eggs.Length);
            foreach (var egg in Eggs)
            {
                CategoryNames(egg.Trigger, out string catJa, out string catEn);
                DateTime at;
                list.Add(new AchievementInfo
                {
                    Id = egg.Id,
                    NameJa = egg.NameJa,
                    NameEn = egg.NameEn,
                    HintJa = egg.HintJa,
                    HintEn = egg.HintEn,
                    MessageJa = egg.MessageJa,
                    MessageEn = egg.MessageEn,
                    CategoryJa = catJa,
                    CategoryEn = catEn,
                    IsDiscovered = _discovered.Contains(egg.Id),
                    DiscoveredAtUtc = _discoveredAt.TryGetValue(egg.Id, out at)
                        ? at : (DateTime?)null
                });
            }
            return list;
        }

        private static bool _initialized;
        private static bool _handlersRegistered;
        private static bool _launchCounted;
        private static DispatcherTimer _periodicTimer;
        private static readonly HashSet<string> _discovered = new HashSet<string>();
        // When each egg was found (UTC). Eggs discovered before this was
        // recorded simply have no entry; the page shows no date for them.
        private static readonly Dictionary<string, DateTime> _discoveredAt =
            new Dictionary<string, DateTime>();
        private static int _launchCount;
        private static string _typedBuffer = string.Empty;
        private static DateTime _lastTypedUtc = DateTime.MinValue;
        private static Egg _pendingKeywordEgg;
        private static DispatcherTimer _pendingKeywordTimer;
        private static readonly List<Key> _keyHistory = new List<Key>();
        private static readonly List<DateTime> _spacePresses = new List<DateTime>();
        private static readonly List<DateTime> _escPresses = new List<DateTime>();
        private static readonly List<DateTime> _shiftPresses = new List<DateTime>();
        private static DateTime _lastInputUtc = DateTime.UtcNow;
        private static bool _idleEggArmed = true;
        private static bool _idle15EggArmed = true;
        // Wall-clock time of the previous periodic tick. The idle eggs
        // compare against _lastInputUtc, so without this a sleep/hibernate
        // gap would count as idle time the moment the machine resumes
        // (the first tick after resume sees "hours since last input").
        private static DateTime _lastTickUtc = DateTime.MinValue;
        private static bool _powerHookRegistered;
        private static readonly TimeSpan PeriodicInterval = TimeSpan.FromSeconds(20);
        private static readonly List<DateTime> _enterPresses = new List<DateTime>();
        private static Window _hookedWindow;
        private static bool _hookedWindowClosed;
        private static DateTime _hookedAtUtc = DateTime.MinValue;
        private static WindowState _lastWindowState = WindowState.Normal;
        private static bool _wasMinimized;
        private static bool _wasLargerThanTiny;
        private static bool _wasHuge;
        private static int _resizeCount;
        private static Size _lastCountedSize;
        private static DispatcherTimer _resizeDebounceTimer;
        // Queue items carry the discovered count at discovery time so the
        // toast header cannot drift when several eggs land back to back
        // (e.g. an egg plus its meta egg) while earlier toasts are showing.
        private static readonly Queue<KeyValuePair<Egg, int>> _toastQueue =
            new Queue<KeyValuePair<Egg, int>>();
        private static bool _toastShowing;
        private static Window _listWindow;
        private static Window _confettiOverlay;
        private static readonly HashSet<Window> _ownWindows = new HashSet<Window>();
        private static bool _effectRunning;
        private static Action _effectCleanup;
        private static int _melodyPlaying;

        private static bool IsJapanese => Pages.UiFeedback.IsJapanese;

        private static string StateFilePath =>
            IOPath.Combine(AppContext.BaseDirectory, "data", "eastereggs.json");

        // Mirror outside the install folder so reinstalling into a new
        // folder does not reset discoveries. The data/ copy stays the
        // one that travels with a portable folder to another PC.
        private static string MirrorStateFilePath
        {
            get
            {
                string localAppData = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(localAppData)) return null;
                return IOPath.Combine(localAppData, "BedrockLauncher",
                    "eastereggs.json");
            }
        }

        private static IEnumerable<string> StateFilePaths
        {
            get
            {
                string primary = StateFilePath;
                yield return primary;
                string mirror = MirrorStateFilePath;
                if (!string.IsNullOrEmpty(mirror) &&
                    !string.Equals(mirror, primary,
                        StringComparison.OrdinalIgnoreCase))
                    yield return mirror;
            }
        }

        public static void Initialize()
        {
            if (_initialized) return;
            try
            {
                // Each stage is guarded on its own so a failure partway
                // through cannot double-register handlers (which would
                // double-count every key) or double-count the launch if
                // Initialize is ever called again.
                if (!_launchCounted)
                {
                    LoadState();
                    if (_launchCount < int.MaxValue) _launchCount++;
                    _launchCounted = true;
                    SaveState();
                }

                if (!_handlersRegistered)
                {
                    EventManager.RegisterClassHandler(typeof(Window),
                        UIElement.PreviewTextInputEvent,
                        new TextCompositionEventHandler(OnPreviewTextInput), true);
                    EventManager.RegisterClassHandler(typeof(Window),
                        UIElement.PreviewKeyDownEvent,
                        new KeyEventHandler(OnPreviewKeyDown), true);
                    EventManager.RegisterClassHandler(typeof(Window),
                        UIElement.PreviewMouseDownEvent,
                        new MouseButtonEventHandler(OnPreviewMouseDown), true);
                    EventManager.RegisterClassHandler(typeof(Window),
                        UIElement.PreviewMouseWheelEvent,
                        new MouseWheelEventHandler((s, e) => NoteInputThrottled()), true);
                    EventManager.RegisterClassHandler(typeof(Window),
                        UIElement.PreviewMouseMoveEvent,
                        new MouseEventHandler((s, e) => NoteInputThrottled()), true);
                    EventManager.RegisterClassHandler(typeof(Window),
                        UIElement.PreviewTouchDownEvent,
                        new EventHandler<TouchEventArgs>((s, e) => NoteInput()), true);
                    _handlersRegistered = true;
                }

                if (_periodicTimer == null)
                {
                    _lastTickUtc = DateTime.UtcNow;
                    _periodicTimer = new DispatcherTimer { Interval = PeriodicInterval };
                    _periodicTimer.Tick += (s, e) => OnTimerTick();
                    _periodicTimer.Start();
                }

                if (!_powerHookRegistered)
                {
                    // Belt and braces next to the tick-gap check: on
                    // suspend/resume restart the idle clock so time spent
                    // asleep never counts toward the idle eggs.
                    Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
                    _powerHookRegistered = true;
                }

                // Date/time/launch checks right away as well: waiting
                // 3 seconds missed e.g. a 23:59 launch's time egg.
                // Toasts queue safely until the main window is active,
                // and every check is idempotent, so the delayed pass
                // below (which also hooks the window) can repeat them.
                try
                {
                    CheckLaunchMilestones();
                    CheckDateTimeEggs();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs immediate startup check failed: " + ex.Message);
                }

                // Startup checks after the main window has a chance to appear.
                var startupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                startupTimer.Tick += (s, e) =>
                {
                    startupTimer.Stop();
                    try
                    {
                        HookMainWindow();
                        CheckLaunchMilestones();
                        CheckDateTimeEggs();
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("EasterEggs startup check failed: " + ex.Message);
                    }
                };
                startupTimer.Start();
                _initialized = true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs.Initialize failed: " + ex.Message);
            }
        }

        // ---------------------------------------------------------- state

        private static void LoadState()
        {
            // Merge every copy: discovered IDs union, launch count max.
            // A missing or broken copy never wipes what the other holds.
            foreach (string path in StateFilePaths)
                LoadStateFile(path);
        }

        private static void LoadStateFile(string path)
        {
            try
            {
                CleanupStaleTempFiles(path);
                if (!File.Exists(path)) return;
                string text = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(text)) return;
                var root = JObject.Parse(text);
                long launchCount = root.Value<long?>("launchCount") ?? 0;
                int parsed = (int)Math.Max(0, Math.Min(launchCount, 1000000));
                if (parsed > _launchCount) _launchCount = parsed;
                if (root["discovered"] == null)
                {
                    // No discovery list at all: keep the launch count, but
                    // do not silently throw the file away on the next save.
                    BackupCorruptStateFile(path, "missing discovered list");
                    return;
                }
                if (!(root["discovered"] is JArray array))
                {
                    BackupCorruptStateFile(path, "discovered is not an array");
                    return;
                }
                foreach (var token in array)
                {
                    if (token.Type != JTokenType.String) continue;
                    string id = token.Value<string>();
                    if (!string.IsNullOrEmpty(id) && Eggs.Any(e => e.Id == id))
                        _discovered.Add(id);
                }
                // Optional discovery dates (absent in older state files).
                // Merge keeps the earliest date either copy recorded, and
                // a dated id counts as discovered even if the other copy's
                // list somehow missed it.
                if (root["discoveredAt"] is JObject dates)
                {
                    foreach (var pair in dates)
                    {
                        if (!Eggs.Any(e => e.Id == pair.Key)) continue;
                        if (!DateTime.TryParse(pair.Value?.Value<string>(),
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal |
                                DateTimeStyles.AssumeUniversal,
                                out DateTime at)) continue;
                        _discovered.Add(pair.Key);
                        if (!_discoveredAt.TryGetValue(pair.Key, out DateTime old) ||
                            at < old)
                            _discoveredAt[pair.Key] = at;
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs state unreadable (" + path +
                    "), keeping the other copy: " + ex.Message);
                // Keep a copy before the next save overwrites the broken
                // file, so a hand-edited or half-written state is not lost.
                BackupCorruptStateFile(path, ex.Message);
            }
        }

        private static void BackupCorruptStateFile(string path, string reason)
        {
            try
            {
                if (!File.Exists(path)) return;
                string backup = path + ".corrupt-" +
                    DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                if (!File.Exists(backup)) File.Copy(path, backup);
                Trace.WriteLine("EasterEggs state backed up to " + backup + " (" + reason + ")");
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs state backup failed: " + ex.Message);
            }
        }

        private static void CleanupStaleTempFiles(string statePath)
        {
            try
            {
                string directory = IOPath.GetDirectoryName(statePath);
                if (!Directory.Exists(directory)) return;
                foreach (string stale in Directory.GetFiles(
                             directory, "eastereggs.json.tmp-*"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(stale) <
                            DateTime.UtcNow.AddDays(-1))
                            File.Delete(stale);
                    }
                    catch { /* best effort */ }
                }
            }
            catch { /* best effort */ }
        }

        private static void SaveState()
        {
            byte[] bytes;
            try
            {
                var dates = new JObject();
                foreach (var pair in _discoveredAt.OrderBy(x => x.Key))
                {
                    if (!_discovered.Contains(pair.Key)) continue;
                    dates[pair.Key] = pair.Value.ToString("o",
                        CultureInfo.InvariantCulture);
                }
                var root = new JObject
                {
                    ["launchCount"] = _launchCount,
                    ["discovered"] = new JArray(_discovered.OrderBy(x => x)),
                    ["discoveredAt"] = dates
                };
                bytes = new UTF8Encoding(false).GetBytes(
                    root.ToString(Formatting.Indented));
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs state serialize failed: " + ex.Message);
                return;
            }
            // Each copy is written independently: one failing (read-only
            // install folder, locked profile) must not block the other.
            foreach (string path in StateFilePaths)
                SaveStateFile(path, bytes);
        }

        private static void SaveStateFile(string path, byte[] bytes)
        {
            string temp = null;
            try
            {
                Directory.CreateDirectory(IOPath.GetDirectoryName(path));
                temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                using (var stream = new FileStream(temp, FileMode.CreateNew,
                           FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    // Flush to disk before the atomic replace so a power
                    // loss cannot leave a zero-length state file behind.
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                temp = null;
            }
            catch (Exception ex)
            {
                // Logged, not shown: a read-only install folder already
                // produces a settings-save warning, and an egg popup for
                // this would be pure noise. Discoveries still count for
                // the rest of the session, and the other copy may have
                // been written fine.
                Trace.WriteLine("EasterEggs state save failed (" + path +
                    "): " + ex.Message);
            }
            finally
            {
                if (temp != null)
                {
                    try { File.Delete(temp); } catch { /* best effort */ }
                }
            }
        }

        // ------------------------------------------------------- discovery

        private static void Discover(Egg egg)
        {
            if (egg == null) return;
            if (_discovered.Contains(egg.Id)) return;
            _discovered.Add(egg.Id);
            _discoveredAt[egg.Id] = DateTime.UtcNow;
            SaveState();
            try { AchievementDiscovered?.Invoke(); }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs listener failed: " + ex.Message);
            }
            _toastQueue.Enqueue(
                new KeyValuePair<Egg, int>(egg, _discovered.Count));
            ShowNextToast();
            CheckMetaEggs();
        }

        private static void DiscoverByKey(EggTrigger trigger, string key)
        {
            Discover(Eggs.FirstOrDefault(e => e.Trigger == trigger && e.Key == key));
        }

        private static void CheckMetaEggs()
        {
            foreach (var egg in Eggs.Where(e => e.Trigger == EggTrigger.Meta))
            {
                if (_discovered.Contains(egg.Id)) continue;
                int threshold = int.Parse(egg.Key, CultureInfo.InvariantCulture);
                // The final meta egg fires when it is the only one left.
                if (_discovered.Count >= threshold ||
                    (threshold == Eggs.Length && _discovered.Count == Eggs.Length - 1))
                {
                    Discover(egg);
                }
            }
        }

        private static void CheckLaunchMilestones()
        {
            foreach (var egg in Eggs.Where(e => e.Trigger == EggTrigger.LaunchCount))
            {
                if (_launchCount >= int.Parse(egg.Key, CultureInfo.InvariantCulture))
                    Discover(egg);
            }
        }

        private static void CheckDateTimeEggs()
        {
            DateTime now = DateTime.Now;
            DiscoverByKey(EggTrigger.Date, now.ToString("MM-dd", CultureInfo.InvariantCulture));
            DiscoverByKey(EggTrigger.TimeOfDay, now.ToString("HH:mm", CultureInfo.InvariantCulture));
            DiscoverByKey(EggTrigger.Weekday, now.DayOfWeek.ToString());
        }

        private static void ResetIdleClock()
        {
            _lastInputUtc = DateTime.UtcNow;
            _idleEggArmed = true;
            _idle15EggArmed = true;
        }

        private static void OnPowerModeChanged(object sender,
            Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode != Microsoft.Win32.PowerModes.Resume &&
                e.Mode != Microsoft.Win32.PowerModes.Suspend)
                return;
            // SystemEvents can raise this off the UI thread.
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    ResetIdleClock();
                    _lastTickUtc = DateTime.UtcNow;
                }));
            }
            else
            {
                ResetIdleClock();
                _lastTickUtc = DateTime.UtcNow;
            }
        }

        private static void OnTimerTick()
        {
            try
            {
                DateTime nowUtc = DateTime.UtcNow;
                // A gap far larger than the tick interval means the
                // machine was asleep/hibernating (or the process was
                // stalled that long): that span must not count as idle
                // time, so restart the idle clock from the resume point.
                // A backwards clock jump gets the same treatment.
                if (_lastTickUtc != DateTime.MinValue &&
                    (nowUtc - _lastTickUtc > TimeSpan.FromTicks(PeriodicInterval.Ticks * 3) ||
                     nowUtc < _lastTickUtc))
                {
                    ResetIdleClock();
                }
                _lastTickUtc = nowUtc;

                HookMainWindow();
                // After the main window has closed the process is on its
                // way out (or waiting on a leftover toast we already
                // cleaned up); do not discover date/time/idle eggs or pop
                // toasts over other applications in that state.
                if (_hookedWindowClosed && GetMainWindow() == null) return;
                CheckDateTimeEggs();
                if (_idleEggArmed &&
                    nowUtc - _lastInputUtc > TimeSpan.FromMinutes(5))
                {
                    _idleEggArmed = false;
                    DiscoverByKey(EggTrigger.WindowOp, "idle-5min");
                }
                if (_idle15EggArmed &&
                    nowUtc - _lastInputUtc > TimeSpan.FromMinutes(15))
                {
                    _idle15EggArmed = false;
                    DiscoverByKey(EggTrigger.WindowOp, "idle-15min");
                }
                // Flush toasts that were deferred while another
                // application had focus.
                ShowNextToast();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs timer failed: " + ex.Message);
            }
        }

        private static void NoteInput()
        {
            _lastInputUtc = DateTime.UtcNow;
            _idleEggArmed = true;
            _idle15EggArmed = true;
        }

        private static void NoteInputThrottled()
        {
            // Mouse move/wheel fire constantly; the idle egg only needs
            // roughly ten-second accuracy.
            if (DateTime.UtcNow - _lastInputUtc > TimeSpan.FromSeconds(10))
                NoteInput();
        }

        // ---------------------------------------------------------- input

        private static DependencyObject ParentOf(DependencyObject element)
        {
            // VisualTreeHelper.GetParent throws for non-visual elements
            // (e.g. a Run inside a RichTextBox), which used to abort the
            // whole input handler; fall back to the logical tree there.
            if (element is Visual || element is System.Windows.Media.Media3D.Visual3D)
                return VisualTreeHelper.GetParent(element);
            return LogicalTreeHelper.GetParent(element);
        }

        private static bool HasAncestor<T>(object source) where T : DependencyObject
        {
            var element = source as DependencyObject;
            while (element != null)
            {
                if (element is T) return true;
                element = ParentOf(element);
            }
            return false;
        }

        private static bool IsInPasswordBox(object source)
        {
            return HasAncestor<PasswordBox>(source) ||
                   HasAncestor<PasswordBox>(Keyboard.FocusedElement);
        }

        private static bool IsInTextInput(object source)
        {
            if (HasAncestor<System.Windows.Controls.Primitives.TextBoxBase>(source) ||
                HasAncestor<PasswordBox>(source))
                return true;
            var element = source as DependencyObject;
            while (element != null)
            {
                if (element is ComboBox combo && combo.IsEditable) return true;
                element = ParentOf(element);
            }
            return false;
        }

        private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            NoteInput();
            // Clicking away from text entry breaks any half-typed keyword
            // or key sequence so fragments from different fields and
            // moments cannot combine into a false discovery.
            if (!IsInTextInput(e.OriginalSource))
            {
                CancelPendingKeyword();
                _typedBuffer = string.Empty;
                _keyHistory.Clear();
            }
        }

        private static void CancelPendingKeyword()
        {
            _pendingKeywordEgg = null;
            if (_pendingKeywordTimer != null) _pendingKeywordTimer.Stop();
        }

        private static void ConfirmPendingKeyword()
        {
            var egg = _pendingKeywordEgg;
            CancelPendingKeyword();
            if (egg == null) return;
            _typedBuffer = string.Empty;
            Discover(egg);
            RunEffect(egg.Id);
        }

        private static void CheckTypedBufferForKeyword()
        {
            var match = Eggs.FirstOrDefault(x =>
                x.Trigger == EggTrigger.Keyword && x.Key == _typedBuffer);
            if (match == null)
            {
                // The word grew past a pending keyword ("java" ->
                // "javascript", "42" -> "420"): it was a longer word or
                // number, not the egg.
                if (_pendingKeywordEgg != null) CancelPendingKeyword();
                return;
            }
            // Hold the discovery briefly: if another letter/digit follows
            // immediately the keyword was only the start of a longer
            // word. A separator or Enter confirms it at once.
            _pendingKeywordEgg = match;
            if (_pendingKeywordTimer == null)
            {
                _pendingKeywordTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(600)
                };
                _pendingKeywordTimer.Tick += (s, e) =>
                {
                    _pendingKeywordTimer.Stop();
                    try { ConfirmPendingKeyword(); }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("EasterEggs keyword confirm failed: " + ex.Message);
                    }
                };
            }
            _pendingKeywordTimer.Stop();
            _pendingKeywordTimer.Start();
        }

        private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            try
            {
                NoteInput();
                if (string.IsNullOrEmpty(e.Text) || IsInPasswordBox(e.OriginalSource))
                    return;
                // PreviewTextInput (unlike PreviewTextInputUpdate) only
                // fires for committed text, so IME composition in progress
                // never reaches the keyword buffer.

                DateTime now = DateTime.UtcNow;
                if (now - _lastTypedUtc > TimeSpan.FromSeconds(3))
                {
                    CancelPendingKeyword();
                    _typedBuffer = string.Empty;
                }
                _lastTypedUtc = now;

                foreach (char raw in e.Text)
                {
                    char c = char.ToLowerInvariant(raw);
                    bool asciiWord = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                    if (!asciiWord)
                    {
                        // Word boundary: confirms a pending keyword and
                        // starts a fresh word, so "render" cannot fire
                        // "ender" and fragments never span words.
                        if (_pendingKeywordEgg != null) ConfirmPendingKeyword();
                        _typedBuffer = string.Empty;
                        continue;
                    }
                    _typedBuffer += c;
                    if (_typedBuffer.Length > 32)
                        _typedBuffer = _typedBuffer.Substring(_typedBuffer.Length - 32);
                    CheckTypedBufferForKeyword();
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs text input failed: " + ex.Message);
            }
        }

        private static readonly Key[] Konami =
        {
            Key.Up, Key.Up, Key.Down, Key.Down,
            Key.Left, Key.Right, Key.Left, Key.Right, Key.B, Key.A
        };

        private static readonly Key[] KonamiReverse =
        {
            Key.Down, Key.Down, Key.Up, Key.Up,
            Key.Right, Key.Left, Key.Right, Key.Left, Key.A, Key.B
        };

        private static readonly Key[] Wiggle =
        {
            Key.Left, Key.Right, Key.Left, Key.Right, Key.Left, Key.Right
        };

        private static readonly Key[] Wasd = { Key.W, Key.A, Key.S, Key.D };

        private static readonly Key[] ArrowsCircle =
        {
            Key.Up, Key.Right, Key.Down, Key.Left,
            Key.Up, Key.Right, Key.Down, Key.Left
        };

        private static readonly Key[] HomeEnd =
        {
            Key.Home, Key.End, Key.Home, Key.End
        };

        private static readonly Key[] PageKeys =
        {
            Key.Prior, Key.Next, Key.Prior, Key.Next
        };

        private static readonly Key[] F9Triple = { Key.F9, Key.F9, Key.F9 };

        private static bool EndsWithSequence(Key[] sequence)
        {
            if (_keyHistory.Count < sequence.Length) return false;
            int offset = _keyHistory.Count - sequence.Length;
            for (int i = 0; i < sequence.Length; i++)
                if (_keyHistory[offset + i] != sequence[i]) return false;
            return true;
        }

        private static int CountRecent(List<DateTime> presses, double seconds)
        {
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-seconds);
            presses.RemoveAll(t => t < cutoff);
            return presses.Count;
        }

        private static bool IsSpaceSpamTarget()
        {
            // Space activates almost every focused control (buttons,
            // checkboxes, combo boxes, list items...). Only count it when
            // focus is on a non-interactive surface, so mashing space on a
            // control keeps doing that control's job undisturbed.
            object focused = Keyboard.FocusedElement;
            return focused == null || focused is Window || focused is Page ||
                   focused is UserControl || focused is Panel ||
                   focused is Border || focused is TextBlock ||
                   focused is Image || focused is Frame;
        }

        private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                NoteInput();
                if (e.IsRepeat) return;

                // With an IME active the real key hides in ImeProcessedKey.
                Key key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
                var modifiers = Keyboard.Modifiers;

                // Dedicated shortcuts first: they reveal nothing about a
                // password field's contents, and marking them handled
                // keeps them from also reaching text editing or the main
                // window's own shortcut handler. Ctrl+T / F5 / Ctrl+1..3
                // are never touched here.
                if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.E)
                {
                    e.Handled = true;
                    DiscoverByKey(EggTrigger.KeySequence, "ctrl-shift-e");
                    ShowEggList();
                    return;
                }
                if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) &&
                    (key == Key.D8 || key == Key.NumPad8))
                {
                    e.Handled = true;
                    DiscoverByKey(EggTrigger.KeySequence, "ctrl-shift-8");
                    return;
                }
                if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) &&
                    (key == Key.D9 || key == Key.NumPad9))
                {
                    e.Handled = true;
                    DiscoverByKey(EggTrigger.KeySequence, "ctrl-shift-9");
                    return;
                }
                if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) &&
                    (key == Key.D1 || key == Key.NumPad1))
                {
                    e.Handled = true;
                    DiscoverByKey(EggTrigger.KeySequence, "ctrl-shift-1");
                    return;
                }

                if (IsInPasswordBox(e.OriginalSource))
                {
                    _shiftPresses.Clear();
                    return;
                }

                bool inText = IsInTextInput(e.OriginalSource);

                if (key == Key.Back && inText && _typedBuffer.Length > 0)
                {
                    _typedBuffer = _typedBuffer.Substring(0, _typedBuffer.Length - 1);
                    _lastTypedUtc = DateTime.UtcNow;
                    CheckTypedBufferForKeyword();
                }
                else if (key == Key.Enter || key == Key.Tab)
                {
                    // Focus is about to move: a half-typed fragment must
                    // not combine with text typed in the next field.
                    if (_pendingKeywordEgg != null) ConfirmPendingKeyword();
                    _typedBuffer = string.Empty;
                }

                // Key sequences only count plain, unmodified presses
                // outside text entry: Ctrl+Left/Right (word navigation),
                // Ctrl+A, IME candidate navigation and arrow-key caret
                // movement must not assemble a Konami code by accident.
                // Modifier keys themselves are not recorded, so Shift+B /
                // Shift+A still completes the code.
                bool plainKey = modifiers == ModifierKeys.None ||
                                modifiers == ModifierKeys.Shift;
                bool sequenceKey = plainKey && !inText &&
                    e.Key != Key.ImeProcessed && e.Key != Key.DeadCharProcessed &&
                    key != Key.System &&
                    key != Key.LeftShift && key != Key.RightShift &&
                    key != Key.LeftCtrl && key != Key.RightCtrl &&
                    key != Key.LeftAlt && key != Key.RightAlt &&
                    key != Key.LWin && key != Key.RWin;
                if (inText) _keyHistory.Clear();
                if (sequenceKey)
                {
                    _keyHistory.Add(key);
                    if (_keyHistory.Count > 16) _keyHistory.RemoveAt(0);

                    if (EndsWithSequence(Konami))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "konami");
                        RunEffect("seq-konami");
                        _keyHistory.Clear();
                    }
                    else if (EndsWithSequence(KonamiReverse))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "konami-rev");
                        _keyHistory.Clear();
                    }
                    else if (EndsWithSequence(Wiggle))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "wiggle");
                        _keyHistory.Clear();
                    }
                    else if (EndsWithSequence(ArrowsCircle))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "arrows-circle");
                        _keyHistory.Clear();
                    }
                    else if (EndsWithSequence(Wasd))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "wasd");
                        _keyHistory.Clear();
                    }
                    else if (EndsWithSequence(HomeEnd))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "home-end");
                        _keyHistory.Clear();
                    }
                    else if (EndsWithSequence(PageKeys))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "page-keys");
                        _keyHistory.Clear();
                    }
                    else if (EndsWithSequence(F9Triple))
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "f9-triple");
                        _keyHistory.Clear();
                    }
                }

                if (key == Key.Space && plainKey && !inText && IsSpaceSpamTarget())
                {
                    _spacePresses.Add(DateTime.UtcNow);
                    if (CountRecent(_spacePresses, 3) >= 10)
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "space-spam");
                        _spacePresses.Clear();
                    }
                }
                if (key == Key.Enter && plainKey && !inText && IsSpaceSpamTarget())
                {
                    _enterPresses.Add(DateTime.UtcNow);
                    if (CountRecent(_enterPresses, 3) >= 5)
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "enter-five");
                        _enterPresses.Clear();
                    }
                }
                if (key == Key.Escape && plainKey)
                {
                    if (_listWindow != null)
                    {
                        // Esc closes our own list instead of counting
                        // toward the triple-escape egg.
                        e.Handled = true;
                        _listWindow.Close();
                        return;
                    }
                    if (!inText)
                    {
                        _escPresses.Add(DateTime.UtcNow);
                        if (CountRecent(_escPresses, 2) >= 3)
                        {
                            DiscoverByKey(EggTrigger.KeySequence, "esc-triple");
                            _escPresses.Clear();
                        }
                    }
                }

                // Shift x5 only counts bare Shift presses outside text
                // entry; any other key in between (capital letters,
                // Shift+arrow selection, Ctrl+Shift+E) resets the run.
                if ((key == Key.LeftShift || key == Key.RightShift) &&
                    (modifiers & ~ModifierKeys.Shift) == ModifierKeys.None && !inText)
                {
                    _shiftPresses.Add(DateTime.UtcNow);
                    if (CountRecent(_shiftPresses, 3) >= 5)
                    {
                        DiscoverByKey(EggTrigger.KeySequence, "shift-five");
                        _shiftPresses.Clear();
                    }
                }
                else if (key != Key.LeftShift && key != Key.RightShift)
                {
                    _shiftPresses.Clear();
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs key input failed: " + ex.Message);
            }
        }

        // --------------------------------------------------------- window

        private static Window GetMainWindow()
        {
            if (_hookedWindow != null && !_hookedWindowClosed)
                return _hookedWindow;
            var window = Application.Current?.MainWindow;
            // Application.MainWindow can point at one of our own toast /
            // list / confetti windows after the real main window closes;
            // never treat those as the main window.
            if (window == null || _ownWindows.Contains(window)) return null;
            if (window == _hookedWindow && _hookedWindowClosed) return null;
            return window;
        }

        private static void OnMainWindowClosed(Window window)
        {
            if (window != _hookedWindow) return;
            _hookedWindowClosed = true;
            // Restore any running effect and close our own windows so a
            // leftover toast/confetti/list cannot keep the process alive
            // after the main window is gone (ShutdownMode defaults to
            // OnLastWindowClose).
            try { CleanupActiveEffect(); } catch { /* best effort */ }
            CancelPendingKeyword();
            _toastQueue.Clear();
            try { _confettiOverlay?.Close(); } catch { /* best effort */ }
            try { _listWindow?.Close(); } catch { /* best effort */ }
        }

        private static void HookMainWindow()
        {
            var window = Application.Current?.MainWindow;
            if (window == null || _ownWindows.Contains(window)) return;
            if (window == _hookedWindow && !_hookedWindowClosed) return;
            if (window == _hookedWindow && _hookedWindowClosed) return;
            _hookedWindow = window;
            _hookedWindowClosed = false;
            _hookedAtUtc = DateTime.UtcNow;
            _lastWindowState = window.WindowState;
            _lastCountedSize = new Size(window.ActualWidth, window.ActualHeight);
            _wasMinimized = window.WindowState == WindowState.Minimized;
            _wasLargerThanTiny = window.ActualWidth > window.MinWidth + 80 ||
                                window.ActualHeight > window.MinHeight + 60;
            _wasHuge = false;

            window.Closed += (s, e) => OnMainWindowClosed(window);

            window.StateChanged += (s, e) =>
            {
                try
                {
                    if (window.WindowState == WindowState.Minimized)
                    {
                        _wasMinimized = true;
                    }
                    else
                    {
                        if (_wasMinimized)
                        {
                            _wasMinimized = false;
                            DiscoverByKey(EggTrigger.WindowOp, "minimize-restore");
                        }
                        if (window.WindowState == WindowState.Maximized)
                            DiscoverByKey(EggTrigger.WindowOp, "maximize");
                        if (_lastWindowState == WindowState.Maximized &&
                            window.WindowState == WindowState.Normal)
                            DiscoverByKey(EggTrigger.WindowOp, "restore-down");
                    }
                    _lastWindowState = window.WindowState;
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs window state failed: " + ex.Message);
                }
            };

            window.SizeChanged += (s, e) =>
            {
                try
                {
                    double width = e.NewSize.Width;
                    double height = e.NewSize.Height;
                    if (width <= 0 || height <= 0) return;
                    // Ignore the initial layout size: on a small screen the
                    // startup size alone must not count as tiny/huge.
                    bool settled = DateTime.UtcNow - _hookedAtUtc >
                                   TimeSpan.FromSeconds(2);
                    if (window.WindowState == WindowState.Normal && settled)
                    {
                        // The main window's minimum size is 1016x700, so
                        // "tiny" means: grow it first, then shrink it back
                        // to (near) that minimum. The old <500x350 test
                        // could never fire and made completion unreachable.
                        if (width > window.MinWidth + 80 ||
                            height > window.MinHeight + 60)
                            _wasLargerThanTiny = true;
                        else if (_wasLargerThanTiny &&
                                 width <= window.MinWidth + 14 &&
                                 height <= window.MinHeight + 14)
                            DiscoverByKey(EggTrigger.WindowOp, "tiny");

                        var work = SystemParameters.WorkArea;
                        bool huge = width >= work.Width * 0.95 &&
                                    height >= work.Height * 0.95;
                        if (huge && !_wasHuge)
                            DiscoverByKey(EggTrigger.WindowOp, "huge");
                        _wasHuge = huge;
                    }

                    // Count resize *sessions*, not SizeChanged events: one
                    // long drag used to count as 10 resizes by itself.
                    // Maximize/minimize/restore do not count either.
                    if (window.WindowState != WindowState.Normal) return;
                    if (_resizeDebounceTimer == null)
                    {
                        _resizeDebounceTimer = new DispatcherTimer
                        {
                            Interval = TimeSpan.FromMilliseconds(600)
                        };
                        _resizeDebounceTimer.Tick += (sender2, e2) =>
                        {
                            _resizeDebounceTimer.Stop();
                            try
                            {
                                var main = GetMainWindow();
                                if (main == null ||
                                    main.WindowState != WindowState.Normal)
                                    return;
                                var size = new Size(main.ActualWidth,
                                                    main.ActualHeight);
                                if (Math.Abs(size.Width - _lastCountedSize.Width) > 20 ||
                                    Math.Abs(size.Height - _lastCountedSize.Height) > 20)
                                {
                                    _lastCountedSize = size;
                                    if (++_resizeCount >= 10)
                                        DiscoverByKey(EggTrigger.WindowOp, "resize-10");
                                }
                            }
                            catch (Exception ex)
                            {
                                Trace.WriteLine("EasterEggs resize check failed: " + ex.Message);
                            }
                        };
                    }
                    _resizeDebounceTimer.Stop();
                    _resizeDebounceTimer.Start();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs size check failed: " + ex.Message);
                }
            };

            window.LocationChanged += (s, e) =>
            {
                try
                {
                    // Near the primary work area's top-left corner. The
                    // lower bound stops windows on a monitor to the left
                    // (negative coordinates) or mostly off-screen from
                    // counting as "in the corner".
                    if (window.WindowState == WindowState.Normal)
                    {
                        var work = SystemParameters.WorkArea;
                        double right = window.Left + window.ActualWidth;
                        double bottom = window.Top + window.ActualHeight;
                        bool atLeft = window.Left >= work.Left - 20 &&
                                      window.Left <= work.Left + 5;
                        bool atRight = right >= work.Right - 5 &&
                                       right <= work.Right + 20;
                        bool atTop = window.Top >= work.Top - 20 &&
                                     window.Top <= work.Top + 5;
                        bool atBottom = bottom >= work.Bottom - 5 &&
                                        bottom <= work.Bottom + 20;
                        if (atLeft && atTop)
                            DiscoverByKey(EggTrigger.WindowOp, "corner");
                        else if (atRight && atTop)
                            DiscoverByKey(EggTrigger.WindowOp, "corner-top-right");
                        else if (atLeft && atBottom)
                            DiscoverByKey(EggTrigger.WindowOp, "corner-bottom-left");
                        else if (atRight && atBottom)
                            DiscoverByKey(EggTrigger.WindowOp, "corner-bottom-right");
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs location check failed: " + ex.Message);
                }
            };
        }

        // ---------------------------------------------------------- toast
        // In-app advancement-style toast (InAppToast): overlay in the
        // bottom-right corner INSIDE the main window, following window
        // moves/resizes. Not a separate topmost window and never the
        // Windows notification center. InAppToast defers while the
        // window is minimized/hidden or another app is in front.

        private static void ShowNextToast()
        {
            while (_toastQueue.Count > 0)
            {
                var item = _toastQueue.Dequeue();
                var egg = item.Key;
                int discoveredCount = item.Value;
                bool ja = IsJapanese;
                InAppToast.Enqueue(new InAppToast.Item
                {
                    Title = (ja ? "実績を達成しました！ " : "Advancement made! ") +
                            discoveredCount + "/" + Eggs.Length,
                    Body = (ja ? egg.NameJa : egg.NameEn) + "\n" +
                           (ja ? egg.MessageJa : egg.MessageEn),
                    IconGlyph = "★",
                    Seconds = 5,
                    OnClick = ShowEggList
                });
            }
            _toastShowing = false;
        }

        private static void ShowEggList()
        {
            try
            {
                // Toggle instead of stacking: the class key handler also
                // fires for the list window itself, so without this guard
                // every Ctrl+Shift+E opened another modal copy.
                if (_listWindow != null)
                {
                    _listWindow.Close();
                    return;
                }
                bool ja = IsJapanese;
                var lines = new List<string>
                {
                    (ja ? "EasterEgg 一覧  " : "Easter eggs  ") +
                    _discovered.Count + "/" + Eggs.Length,
                    string.Empty
                };
                foreach (var egg in Eggs)
                {
                    if (_discovered.Contains(egg.Id))
                        lines.Add("★ " + (ja ? egg.NameJa : egg.NameEn) + " — " +
                                  (ja ? egg.MessageJa : egg.MessageEn));
                    else
                        lines.Add("？ " + (ja ? "ヒント: " + egg.HintJa : "Hint: " + egg.HintEn));
                }

                var window = new Window
                {
                    Title = ja ? "EasterEgg 一覧" : "Easter eggs",
                    Width = 520,
                    Height = 640,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new TextBlock
                        {
                            Text = string.Join(Environment.NewLine, lines),
                            Margin = new Thickness(16),
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 13
                        }
                    }
                };
                var main = GetMainWindow();
                if (main != null && main.IsVisible)
                    window.Owner = main;
                _listWindow = window;
                _ownWindows.Add(window);
                window.Closed += (s, e) =>
                {
                    _ownWindows.Remove(window);
                    if (_listWindow == window) _listWindow = null;
                    // Flush any toast deferred behind the modal list.
                    ShowNextToast();
                };
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs list failed: " + ex.Message);
                if (_listWindow != null)
                {
                    _ownWindows.Remove(_listWindow);
                    _listWindow = null;
                }
            }
        }

        // -------------------------------------------------------- effects

        private static void RunEffect(string eggId)
        {
            try
            {
                bool animationsDisabled = false;
                try
                {
                    animationsDisabled = Properties.LauncherSettings
                        .Default.DisableAnimations;
                }
                catch { /* default to animated */ }
                if (animationsDisabled && eggId != "kw-music" &&
                    eggId != "kw-fireworks")
                    return;
                switch (eggId)
                {
                    case "seq-konami":
                    case "kw-rainbow":
                        RainbowEffect();
                        break;
                    case "kw-australia":
                        FlipEffect();
                        break;
                    case "kw-party":
                        ConfettiEffect();
                        break;
                    case "kw-music":
                        MelodyEffect();
                        break;
                    case "kw-gravity":
                        BounceEffect();
                        break;
                    case "kw-ghost":
                        GhostEffect();
                        break;
                    case "kw-spin":
                        SpinEffect();
                        break;
                    case "kw-disco":
                        DiscoEffect();
                        break;
                    case "kw-snow":
                    case "kw-sparkle":
                        ConfettiEffect();
                        break;
                    case "kw-fireworks":
                        if (!animationsDisabled) ConfettiEffect();
                        MelodyEffect();
                        break;
                    case "kw-mirror":
                        MirrorEffect();
                        break;
                    case "kw-zoom":
                        ZoomEffect();
                        break;
                    case "kw-shake":
                        ShakeEffect();
                        break;
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs effect failed: " + ex.Message);
            }
        }

        private static FrameworkElement MainContent()
        {
            return GetMainWindow()?.Content as FrameworkElement;
        }

        private static void CleanupActiveEffect()
        {
            var cleanup = _effectCleanup;
            _effectCleanup = null;
            if (cleanup != null) cleanup();
        }

        // Restores a dependency property to its previous local value.
        // ClearValue when there was none, so style setters / dynamic
        // resources / bindings that supplied the old value take over
        // again instead of being overwritten by a captured snapshot.
        private static void RestoreLocalValue(DependencyObject target,
                                              DependencyProperty property,
                                              object originalLocalValue)
        {
            if (originalLocalValue == DependencyProperty.UnsetValue)
                target.ClearValue(property);
            else
                target.SetValue(property, originalLocalValue);
        }

        private static void WithTransform(Action<FrameworkElement, Transform> apply)
        {
            var content = MainContent();
            if (content == null || _effectRunning) return;
            _effectRunning = true;
            object originalTransform =
                content.ReadLocalValue(UIElement.RenderTransformProperty);
            object originalOrigin =
                content.ReadLocalValue(UIElement.RenderTransformOriginProperty);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            Action cleanup = null;
            cleanup = () =>
            {
                timer.Stop();
                if (_effectCleanup == cleanup) _effectCleanup = null;
                try
                {
                    if (content.RenderTransform is RotateTransform rotate)
                        rotate.BeginAnimation(RotateTransform.AngleProperty, null);
                    if (content.RenderTransform is TranslateTransform translate)
                    {
                        translate.BeginAnimation(TranslateTransform.YProperty, null);
                        translate.BeginAnimation(TranslateTransform.XProperty, null);
                    }
                    if (content.RenderTransform is ScaleTransform scale)
                    {
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    }
                    RestoreLocalValue(content, UIElement.RenderTransformProperty,
                                      originalTransform);
                    RestoreLocalValue(content, UIElement.RenderTransformOriginProperty,
                                      originalOrigin);
                }
                finally
                {
                    _effectRunning = false;
                }
            };
            _effectCleanup = cleanup;
            timer.Tick += (s, e) =>
            {
                try { cleanup(); }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs transform restore failed: " + ex.Message);
                }
            };
            try
            {
                content.RenderTransformOrigin = new Point(0.5, 0.5);
                apply(content, content.RenderTransform);
                timer.Start();
            }
            catch (Exception ex)
            {
                // Never leave the content flipped/spinning or the effect
                // flag stuck because setup failed halfway.
                Trace.WriteLine("EasterEggs transform effect failed: " + ex.Message);
                try { cleanup(); } catch { /* already logged */ }
            }
        }

        private static void FlipEffect()
        {
            WithTransform((content, original) =>
            {
                content.RenderTransform = new ScaleTransform(1, -1);
            });
        }

        private static void MirrorEffect()
        {
            WithTransform((content, original) =>
            {
                content.RenderTransform = new ScaleTransform(-1, 1);
            });
        }

        private static void ZoomEffect()
        {
            WithTransform((content, original) =>
            {
                var scale = new ScaleTransform(1, 1);
                content.RenderTransform = scale;
                var animation = new DoubleAnimation(1, 1.08,
                    TimeSpan.FromMilliseconds(450))
                {
                    AutoReverse = true,
                    RepeatBehavior = new RepeatBehavior(3),
                    EasingFunction = new QuadraticEase
                    {
                        EasingMode = EasingMode.EaseInOut
                    }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
            });
        }

        private static void ShakeEffect()
        {
            WithTransform((content, original) =>
            {
                var translate = new TranslateTransform();
                content.RenderTransform = translate;
                translate.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, 12, TimeSpan.FromMilliseconds(60))
                    {
                        AutoReverse = true,
                        RepeatBehavior = new RepeatBehavior(10)
                    });
            });
        }

        private static void SpinEffect()
        {
            WithTransform((content, original) =>
            {
                var rotate = new RotateTransform(0);
                content.RenderTransform = rotate;
                rotate.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.5))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
                    });
            });
        }

        private static void BounceEffect()
        {
            WithTransform((content, original) =>
            {
                var translate = new TranslateTransform();
                content.RenderTransform = translate;
                translate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, 40, TimeSpan.FromMilliseconds(350))
                    {
                        AutoReverse = true,
                        RepeatBehavior = new RepeatBehavior(4),
                        EasingFunction = new BounceEase { Bounces = 3, Bounciness = 2 }
                    });
            });
        }

        private static void GhostEffect()
        {
            var window = GetMainWindow();
            if (window == null || _effectRunning) return;
            _effectRunning = true;
            object originalOpacity =
                window.ReadLocalValue(UIElement.OpacityProperty);
            double original = window.Opacity;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
            Action cleanup = null;
            cleanup = () =>
            {
                timer.Stop();
                if (_effectCleanup == cleanup) _effectCleanup = null;
                try
                {
                    window.BeginAnimation(UIElement.OpacityProperty, null);
                    RestoreLocalValue(window, UIElement.OpacityProperty,
                                      originalOpacity);
                }
                finally
                {
                    _effectRunning = false;
                }
            };
            _effectCleanup = cleanup;
            timer.Tick += (s, e) =>
            {
                try { cleanup(); }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs ghost restore failed: " + ex.Message);
                }
            };
            try
            {
                window.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(original, 0.35, TimeSpan.FromSeconds(1))
                    {
                        AutoReverse = true,
                        RepeatBehavior = new RepeatBehavior(2)
                    });
                timer.Start();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs ghost effect failed: " + ex.Message);
                try { cleanup(); } catch { /* already logged */ }
            }
        }

        private static void RainbowEffect()
        {
            ColorCycleEffect(new[]
            {
                Colors.Red, Colors.Orange, Colors.Gold, Colors.LimeGreen,
                Colors.DeepSkyBlue, Colors.MediumPurple, Colors.HotPink
            });
        }

        private static void DiscoEffect()
        {
            ColorCycleEffect(new[]
            {
                Colors.Magenta, Colors.Cyan, Colors.Yellow, Colors.Lime,
                Colors.OrangeRed, Colors.BlueViolet
            });
        }

        private static void ColorCycleEffect(Color[] colors)
        {
            // Cycle the content grid's background, not the window's:
            // the grid fills the window, so the old window-background
            // cycle was completely hidden behind it (rainbow/disco
            // appeared to do nothing).
            var content = MainContent() as Panel;
            if (content == null || _effectRunning) return;
            _effectRunning = true;
            object originalBackground =
                content.ReadLocalValue(Panel.BackgroundProperty);
            int index = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            var stopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
            Action cleanup = null;
            cleanup = () =>
            {
                stopTimer.Stop();
                timer.Stop();
                if (_effectCleanup == cleanup) _effectCleanup = null;
                try
                {
                    RestoreLocalValue(content, Panel.BackgroundProperty,
                                      originalBackground);
                }
                finally
                {
                    _effectRunning = false;
                }
            };
            _effectCleanup = cleanup;
            timer.Tick += (s, e) =>
            {
                try
                {
                    content.Background =
                        new SolidColorBrush(colors[index++ % colors.Length]);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs color effect failed: " + ex.Message);
                    try { cleanup(); } catch { /* already logged */ }
                }
            };
            stopTimer.Tick += (s, e) =>
            {
                try { cleanup(); }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs color restore failed: " + ex.Message);
                }
            };
            try
            {
                timer.Start();
                stopTimer.Start();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs color effect failed: " + ex.Message);
                try { cleanup(); } catch { /* already logged */ }
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex,
                                                      IntPtr dwNewLong);

        private static void MakeClickThrough(Window window)
        {
            // IsHitTestVisible=false alone does not make a top-level WPF
            // window click-through at the OS level; the overlay would
            // swallow clicks meant for the launcher underneath.
            const int GwlExStyle = -20;
            const long WsExTransparent = 0x00000020L;
            const long WsExNoActivate = 0x08000000L;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            long style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
            SetWindowLongPtr(handle, GwlExStyle,
                new IntPtr(style | WsExTransparent | WsExNoActivate));
        }

        private static void ConfettiEffect()
        {
            var main = GetMainWindow();
            if (main == null || _confettiOverlay != null) return;
            if (main.ActualWidth <= 0 || main.ActualHeight <= 0) return;
            var canvas = new Canvas { IsHitTestVisible = false };
            var overlay = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                // Owned: stays above the main window (below the topmost
                // toast), and closes/minimizes together with it.
                Owner = main,
                Left = main.Left,
                Top = main.Top,
                Width = main.ActualWidth,
                Height = main.ActualHeight,
                Content = canvas
            };
            _confettiOverlay = overlay;
            _ownWindows.Add(overlay);
            overlay.SourceInitialized += (s, e) =>
            {
                try { MakeClickThrough(overlay); }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs confetti click-through failed: " + ex.Message);
                }
            };
            var random = new Random();
            var pieces = new List<(Rectangle Rect, double Speed, double Drift)>();
            var palette = new[]
            {
                Brushes.Red, Brushes.Gold, Brushes.LimeGreen,
                Brushes.DeepSkyBlue, Brushes.HotPink, Brushes.MediumPurple
            };
            for (int i = 0; i < 90; i++)
            {
                var rect = new Rectangle
                {
                    Width = random.Next(6, 12),
                    Height = random.Next(8, 16),
                    Fill = palette[random.Next(palette.Length)],
                    RenderTransform = new RotateTransform(random.Next(360))
                };
                Canvas.SetLeft(rect, random.NextDouble() * Math.Max(1, overlay.Width));
                Canvas.SetTop(rect, -random.NextDouble() * overlay.Height * 0.6);
                canvas.Children.Add(rect);
                pieces.Add((rect, random.Next(3, 8), random.NextDouble() * 2 - 1));
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            var stopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            EventHandler followMain = (s, e) =>
            {
                try
                {
                    overlay.Left = main.Left;
                    overlay.Top = main.Top;
                    overlay.Width = main.ActualWidth;
                    overlay.Height = main.ActualHeight;
                }
                catch { /* main window going away */ }
            };
            SizeChangedEventHandler followMainSize = (s, e) => followMain(s, e);
            main.LocationChanged += followMain;
            main.SizeChanged += followMainSize;
            timer.Tick += (s, e) =>
            {
                try
                {
                    foreach (var piece in pieces)
                    {
                        Canvas.SetTop(piece.Rect, Canvas.GetTop(piece.Rect) + piece.Speed);
                        Canvas.SetLeft(piece.Rect, Canvas.GetLeft(piece.Rect) + piece.Drift);
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EasterEggs confetti tick failed: " + ex.Message);
                    try { overlay.Close(); } catch { /* already closing */ }
                }
            };
            stopTimer.Tick += (s, e) =>
            {
                stopTimer.Stop();
                timer.Stop();
                try { overlay.Close(); } catch { /* already closing */ }
            };
            overlay.Closed += (s, e) =>
            {
                stopTimer.Stop();
                timer.Stop();
                main.LocationChanged -= followMain;
                main.SizeChanged -= followMainSize;
                _ownWindows.Remove(overlay);
                if (_confettiOverlay == overlay) _confettiOverlay = null;
            };
            try
            {
                overlay.Show();
                timer.Start();
                stopTimer.Start();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EasterEggs confetti failed: " + ex.Message);
                try { overlay.Close(); }
                catch
                {
                    _ownWindows.Remove(overlay);
                    if (_confettiOverlay == overlay) _confettiOverlay = null;
                }
            }
        }

        private static void MelodyEffect()
        {
            // One melody at a time: retyping "music" must not stack
            // overlapping beep threads on the thread pool.
            if (Interlocked.CompareExchange(ref _melodyPlaying, 1, 0) != 0)
                return;
            Task.Run(() =>
            {
                try
                {
                    var notes = new[]
                    {
                        (659, 160), (659, 160), (0, 160), (659, 160), (0, 160),
                        (523, 160), (659, 160), (0, 160), (784, 320), (0, 320),
                        (392, 320)
                    };
                    foreach (var note in notes)
                    {
                        if (note.Item1 > 0) Console.Beep(note.Item1, note.Item2);
                        else Thread.Sleep(note.Item2);
                    }
                }
                catch (Exception ex)
                {
                    // No beeper available: the egg still counts.
                    Trace.WriteLine("EasterEggs melody failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _melodyPlaying, 0);
                }
            });
        }
    }
}
