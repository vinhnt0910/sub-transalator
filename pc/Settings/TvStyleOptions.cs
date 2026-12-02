namespace Ps5SubTranslator.Settings;

/// <summary>The choices the window offers for each <see cref="TvStyle"/> setting, as (label, value) pairs.</summary>
public static class TvStyleOptions
{
  /// <summary><see cref="TvStyle.SpeakerColor"/>: same colour as the text.</summary>
  public const string SpeakerColorText = "text";

  /// <summary>
  /// <see cref="TvStyle.SpeakerColor"/>: no name on the TV. The name is still read and sent to the AI (it picks the
  /// pronouns by it); only the Vietnamese line is shown.
  /// </summary>
  public const string SpeakerColorHidden = "hidden";

  /// <summary>Default <see cref="TvStyle.SpeakerColor"/>: amber, readable over most scenes.</summary>
  public const string DefaultSpeakerColor = "#FBBF24";

  /// <summary>Default <see cref="TvStyle.BoxColor"/>: screen translation boxes in the menu's own colour.</summary>
  public const string BoxColorMenu = "menu";

  /// <summary>Looks of the screen translation boxes.</summary>
  public static readonly IReadOnlyList<(string Label, string Value)> BoxColors =
    [("Trùng màu menu game", BoxColorMenu), ("Nền tối", "dark")];

  /// <summary>
  /// Default <see cref="TvStyle.Transition"/>: the next line replaces the shown one in place with a short cross-fade,
  /// like film and game subtitles. Whole-line subtitles read more easily in place than scrolling (Ofcom, live-caption
  /// studies), and text that does not move while it is read tires the eye less (Google's caption stability study).
  /// </summary>
  public const string DefaultTransition = "fade";

  /// <summary>Roll-up: the line being read moves up into a smaller, dimmer previous line when the next one comes.</summary>
  public const string RollUpTransition = "rollup";

  /// <summary>Line changes on the TV.</summary>
  public static readonly IReadOnlyList<(string Label, string Value)> Transitions =
    [("Thay tại chỗ – như phụ đề phim (khuyên dùng)", DefaultTransition),
     ("Cuộn 2 dòng – câu trước thu nhỏ, mờ phía trên", RollUpTransition), ("Hiện tức thì", "none")];

  /// <summary>Default <see cref="TvStyle.ScalePercent"/>: the game's own subtitle size.</summary>
  public const int DefaultScale = 100;

  /// <summary>Text sizes.</summary>
  public static readonly IReadOnlyList<(string Label, int Value)> Scales =
    Enumerable.Range(0, 9).Select(i => 80 + (i * 5)).Select(v => (v == DefaultScale ? "100% – bằng chữ game" : $"{v}%", v)).ToList();   // 80% .. 120%

  /// <summary>Box darkness.</summary>
  public static readonly IReadOnlyList<(string Label, int Value)> Backgrounds =
    [("Không nền", 0), ("Nhạt", 35), ("Vừa", 65), ("Đậm", 85)];

  /// <summary>
  /// Fixed heights: vertical centre of the subtitle, percent of the screen height. Games put their own subtitle at
  /// about 80-90 %, so that band has fine 2 % steps to sit just above or below it.
  /// </summary>
  public static readonly IReadOnlyList<(string Label, int Value)> Positions =
  [
    ("94% – sát đáy", 94), ("92%", 92), ("90%", 90), ("88%", 88), ("86% – thấp", 86), ("84%", 84), ("82%", 82),
    ("80% – giữa-thấp", 80), ("78%", 78), ("76%", 76), ("74%", 74), ("72% – cao", 72), ("68%", 68), ("64%", 64),
  ];

  /// <summary>
  /// Fonts with every Vietnamese letter: four built into the TV (its other built-in fonts lack most of them) and
  /// five OFL fonts packed in the TV app ("asset:Name.ttf" = variable font, "asset:Name" = static family).
  /// </summary>
  public static readonly IReadOnlyList<(string Label, string Value)> Fonts =
  [
    ("Roboto (mặc định)", "sans-serif"), ("Roboto hẹp", "sans-serif-condensed"),
    ("Be Vietnam Pro (hiện đại)", "asset:BeVietnamPro"), ("Nunito (chữ tròn)", "asset:Nunito.ttf"),
    ("Montserrat (rõ, đậm)", "asset:Montserrat.ttf"), ("Lora (có chân, mềm)", "asset:Lora.ttf"),
    ("Alegreya (thư pháp, hợp game cổ trang)", "asset:Alegreya.ttf"),
    ("Noto Serif (có chân)", "serif"), ("Droid Sans Mono (đơn cách)", "monospace"),
  ];

  /// <summary>Letter edges.</summary>
  public static readonly IReadOnlyList<(string Label, string Value)> Edges =
    [("Viền mảnh (sắc như game)", "outline"), ("Viền đậm", "outline-bold"), ("Bóng mờ (kiểu cũ)", "shadow"), ("Không viền", "none")];

  /// <summary>Full-resolution drawing on 4K TVs.</summary>
  public static readonly IReadOnlyList<(string Label, bool Value)> Sharpness =
    [("Bật – vẽ đúng 4K", true), ("Tắt – kiểu cũ", false)];

  /// <summary>Font weights.</summary>
  public static readonly IReadOnlyList<(string Label, int Value)> Weights =
    [("Rất mảnh", 100), ("Mảnh", 300), ("Thường", 400), ("Vừa", 500), ("Đậm", 700)];

  /// <summary>
  /// Text colours: whites only, like game subtitles. Three rows from bright to dim: neutral, warm (ivory, paper) and
  /// cool (silver, blue-white), so the subtitle can match how bright and how warm a game's own text is.
  /// </summary>
  public static readonly IReadOnlyList<(string Label, string Value)> TextColors =
  [
    ("Trắng tinh", "#FFFFFF"), ("Trắng sáng", "#F5F5F5"), ("Trắng dịu", "#EBEBEB"), ("Trắng xám nhạt", "#E0E0E0"),
    ("Trắng xám", "#D6D6D6"), ("Xám sáng", "#CACACA"), ("Xám bạc", "#BDBDBD"), ("Xám vừa", "#A8A8A8"),
    ("Trắng sữa", "#FFFDF7"), ("Trắng ngà", "#F4F0E6"), ("Trắng kem", "#EEE7D7"), ("Trắng giấy cũ", "#E6DDCB"),
    ("Ngà ấm", "#DCD6CA"), ("Ngà xám", "#D2CBBE"), ("Be nhạt", "#C8BFAE"), ("Be xám", "#BAB2A3"),
    ("Trắng lạnh", "#F7FAFF"), ("Trắng tuyết", "#EEF3FA"), ("Trắng xanh nhạt", "#E3EAF3"), ("Bạc sáng", "#D9DEE5"),
    ("Bạc lạnh", "#C9CCD1"), ("Bạc xanh", "#BCC3CC"), ("Xám thép nhạt", "#AEB5BF"), ("Xám thép", "#A0A7B1"),
  ];

  /// <summary>
  /// Speaker name colours: one colour for every name, picked from vivid swatches that stay readable over dark and
  /// bright scenes (automatic per-name or read-from-game colours came out washed out or random).
  /// </summary>
  public static readonly IReadOnlyList<(string Label, string Value)> SpeakerColors =
  [
    ("Không hiện tên", SpeakerColorHidden),
    ("Giống màu chữ", SpeakerColorText),
    ("Vàng hổ phách", DefaultSpeakerColor), ("Vàng chanh", "#FDE047"), ("Vàng kim", "#E8C15A"), ("Cam", "#FB923C"),
    ("Đỏ san hô", "#F87171"), ("Hồng", "#F472B6"), ("Hồng phấn", "#F9A8D4"), ("Tím", "#A78BFA"),
    ("Tím oải hương", "#C4B5FD"), ("Xanh dương", "#60A5FA"), ("Xanh da trời", "#7DD3FC"), ("Xanh ngọc", "#22D3EE"),
    ("Ngọc lam", "#2DD4BF"), ("Xanh lá", "#4ADE80"), ("Xanh nõn chuối", "#A3E635"),
  ];
}
