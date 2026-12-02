// 主題核心：默認配置、兩靶投影的合併、當前主題狀態、HTML 樣式發射。
//
// 一個主題是一份 Typst 記錄：
//   (Typst: (TextSize: 1.5em, ColorBack: rgb("#000"), ...),
//    Css:   ("--tswg-scrptm-bg": "#000000", ...))
//
// Typst 投影管 PDF 靶；Css 投影管 HTML 靶。兩份值各寫各的（用戶 2026-11-30 決定，
// 不要求單一真相），但鍵由本檔的 Resolve 統一校驗：不認識的鍵、值型別不對、
// 或某一靶缺席，都在合併階段報錯，不會靜默失效。
//
// 分層：默認值 <- 主題 <- 文檔級覆蓋。後者蓋前者。
// 派生主題寫 `(..Base, ColorBack: rgb("#2b2b2b"))` 即可，字典展開天然右蓋左。
//
// 為甚麼要有 State：
// 文檔正文裏的輔助函數（列表門面 I、列表重造 Render、詞條殼 RenderTerm、
// AI 會話的 Round/Sesn）在文檔作用域求值，拿不到 _Show 的參數。
// _Show 在開頭把解析結果寫進 State，這些輔助函數用 context 讀，便能看到同一份主題。
// 不用 sys.inputs，故 tinymist 預覽照常。

#import "Enum/Cfg.typ" as Base
#import "Enum/Html.typ" as Html

// ── 默認值：PDF 靶 ────────────────────────────────────────
// 一律引用 Base 的常量，不在本檔重複字面量；Base 改名時此處會編譯報錯。

#let DefaultTypst = (
	TextSize: Base.TextSize,
	RawTextSize: Base.RawTextSize,
	RawInset: Base.RawInset,
	RawTheme: "DarkModern.tmTheme",
	ColorStrong: Base.ColorStrong,
	CjkStroke_Regular: Base.CjkStroke_Regular,
	CjkStroke_Bold: Base.CjkStroke_Bold,
	CjkChars: Base.CjkChars,
	ColorFore: Base.ColorFore,
	ColorBack: Base.ColorBack,
	ColorCodeBack: Base.ColorCodeBack,
	ColorInlineCodeBack: Base.ColorInlineCodeBack,
	ColorCodeBorder: Base.ColorCodeBorder,
	StrokeCodeBorder: Base.StrokeCodeBorder,
	SpacingQuote: Base.SpacingQuote,
	SpacingLeading: Base.SpacingLeading,
	ParSpacing: Base.ParSpacing,
	CustomPSpacing: Base.CustomPSpacing,
	SpacingHeadingAbove: Base.SpacingHeadingAbove,
	SpacingHeadingBelow: Base.SpacingHeadingBelow,
	SpacingTitleAbove: Base.SpacingTitleAbove,
	SpacingTitleBelow: Base.SpacingTitleBelow,
	ColorQuoteBack: Base.ColorQuoteBack,
	ColorQuoteBorder: Base.ColorQuoteBorder,
	ColorQuoteLeftBorder: Base.ColorQuoteLeftBorder,
	ColorRefText: Base.ColorRefText,
	ColorRefUnderline: Base.ColorRefUnderline,
	ColorLinkText: Base.ColorLinkText,
	ColorCodeLangLabel: Base.ColorCodeLangLabel,
	CodeLangLabelTextSize: Base.CodeLangLabelTextSize,
	ColorVertBar: Base.ColorVertBar,
	ColorTitleUnderbar: Base.ColorTitleUnderbar,
	ColorVertBarSize: Base.ColorVertBarSize,
	ColorHeadingNum: Base.ColorHeadingNum,
	ColorListNum: Base.ColorListNum,
	FigureCaptionTextSize: Base.FigureCaptionTextSize,
	FigureCaptionTextColor: Base.FigureCaptionTextColor,
	FirstLineIndent: Base.FirstLineIndent,
	CustomPIndent: Base.CustomPIndent,
	ListIndent: Base.ListIndent,
	EnumIndent: Base.EnumIndent,
)

// ── 默認值：HTML 靶的 CSS 變量 ───────────────────────────
// 鍵就是 CSS 自訂屬性的名字，值就是 CSS 值。發射時原樣寫成 `鍵: 值;`，
// 故主題作者不必學第二套命名規則。HTML 端的樣式表（Article.css 與本檔的 Sheet）
// 全部只引用這些變量。

#let DefaultCss = (
	"--tswg-scrptm-bg": "#000000",
	"--tswg-scrptm-fg": "#ffffff",
	"--tswg-scrptm-em": "16.5pt",
	"--tswg-scrptm-line-height": "1.727",
	"--tswg-scrptm-link": "#00dddd",
	"--tswg-scrptm-strong": "#00ffff",
	"--tswg-scrptm-heading": "#ffffff",
	"--tswg-scrptm-caption": "#d7d7d7",
	"--tswg-scrptm-code-bg": "#002020",
	"--tswg-scrptm-code-fg": "#cccccc",
	"--tswg-scrptm-code-border": "#006060",
	"--tswg-scrptm-inline-code-bg": "#004040",
	"--tswg-scrptm-inline-code-fg": "#ffffff",
	"--tswg-scrptm-quote-bg": "#002020",
	"--tswg-scrptm-quote-border": "#006060",
	"--tswg-scrptm-quote-left-border": "#008888",
	"--tswg-scrptm-table-border": "#ffffff",
	"--tswg-scrptm-list-num": "#e6e6e6",
	"--tswg-scrptm-heading-num": "#e6e6e6",
	"--tswg-scrptm-heading-bar": "#00aaaa",
	"--tswg-scrptm-code-lang": "#00cccc",
	"--tswg-scrptm-term-border": "#008888",
)

// ── 合併 ──────────────────────────────────────────────────
// 派生值（別名）必須在合併之後重算：主題只改源頭時，例如只把 ColorCodeBack
// 改成淺灰，ColorQuoteBack 要跟着變，不能留在舊默認上。

#let At(Dict, Key, Default) = Dict.at(Key, default: Default)

#let Resolve(theme) = {
	let T = if theme == none { (:) } else { theme.at("Typst", default: (:)) }
	let Css = if theme == none { (:) } else { theme.at("Css", default: (:)) }

	let ColorRef = At(T, "ColorRefText", Base.ColorRefText)
	let VertBar = At(T, "ColorVertBar", Base.ColorVertBar)
	let FirstIndent = At(T, "FirstLineIndent", Base.FirstLineIndent)

	let Typst = (
		TextSize: At(T, "TextSize", Base.TextSize),
		RawTextSize: At(T, "RawTextSize", Base.RawTextSize),
		RawInset: At(T, "RawInset", Base.RawInset),
		RawTheme: At(T, "RawTheme", "DarkModern.tmTheme"),
		ColorStrong: At(T, "ColorStrong", Base.ColorStrong),
		CjkStroke_Regular: At(T, "CjkStroke_Regular", Base.CjkStroke_Regular),
		CjkStroke_Bold: At(T, "CjkStroke_Bold", Base.CjkStroke_Bold),
		CjkChars: At(T, "CjkChars", Base.CjkChars),
		ColorFore: At(T, "ColorFore", Base.ColorFore),
		ColorBack: At(T, "ColorBack", Base.ColorBack),
		ColorCodeBack: At(T, "ColorCodeBack", Base.ColorCodeBack),
		ColorInlineCodeBack: At(T, "ColorInlineCodeBack", Base.ColorInlineCodeBack),
		ColorCodeBorder: At(T, "ColorCodeBorder", Base.ColorCodeBorder),
		StrokeCodeBorder: At(T, "StrokeCodeBorder", Base.StrokeCodeBorder),
		SpacingQuote: At(T, "SpacingQuote", Base.SpacingQuote),
		SpacingLeading: At(T, "SpacingLeading", Base.SpacingLeading),
		ParSpacing: At(T, "ParSpacing", Base.ParSpacing),
		CustomPSpacing: At(T, "CustomPSpacing", Base.CustomPSpacing),
		SpacingHeadingAbove: At(T, "SpacingHeadingAbove", Base.SpacingHeadingAbove),
		SpacingHeadingBelow: At(T, "SpacingHeadingBelow", Base.SpacingHeadingBelow),
		SpacingTitleAbove: At(T, "SpacingTitleAbove", Base.SpacingTitleAbove),
		SpacingTitleBelow: At(T, "SpacingTitleBelow", Base.SpacingTitleBelow),
		ColorQuoteBack: At(T, "ColorQuoteBack", At(T, "ColorCodeBack", Base.ColorCodeBack)),
		ColorQuoteBorder: At(T, "ColorQuoteBorder", At(T, "ColorCodeBorder", Base.ColorCodeBorder)),
		ColorQuoteLeftBorder: At(T, "ColorQuoteLeftBorder", Base.ColorQuoteLeftBorder),
		ColorRefText: ColorRef,
		ColorRefUnderline: At(T, "ColorRefUnderline", ColorRef),
		ColorLinkText: At(T, "ColorLinkText", ColorRef),
		ColorCodeLangLabel: At(T, "ColorCodeLangLabel", ColorRef),
		CodeLangLabelTextSize: At(T, "CodeLangLabelTextSize", Base.CodeLangLabelTextSize),
		ColorVertBar: VertBar,
		ColorTitleUnderbar: At(T, "ColorTitleUnderbar", VertBar),
		ColorVertBarSize: At(T, "ColorVertBarSize", Base.ColorVertBarSize),
		ColorHeadingNum: At(T, "ColorHeadingNum", Base.ColorHeadingNum),
		ColorListNum: At(T, "ColorListNum", Base.ColorListNum),
		FigureCaptionTextSize: At(T, "FigureCaptionTextSize", Base.FigureCaptionTextSize),
		FigureCaptionTextColor: At(T, "FigureCaptionTextColor", Base.FigureCaptionTextColor),
		FirstLineIndent: FirstIndent,
		CustomPIndent: At(T, "CustomPIndent", FirstIndent),
		ListIndent: At(T, "ListIndent", FirstIndent),
		EnumIndent: At(T, "EnumIndent", FirstIndent),
	)

	for (Key, Value) in Css {
		if type(Value) != str {
			panic("主題的 Css 投影必須是字串：鍵 " + Key + " 的值型別是 " + str(type(Value)))
		}
	}

	(Typst: Typst, Css: (: ..DefaultCss, ..Css))
}

// ── 當前主題 ──────────────────────────────────────────────

#let State = state("tswg-scrptm-theme", Resolve(none))

// ── HTML 靶：變量與落地規則 ───────────────────────────────
// 變量原樣寫進行內 style，故片段搬到哪裏都自帶主題；
// 落地規則放 <style>，讓 tinymist 的 HTML 導出即使沒有 Article.css 也看得到顏色與字號。
//
// 落地規則的邊界：凡是結構上會與 Article.css 疊在同一塊盒子上的層（pre、code），
// 只寫顏色與字號，不寫框、底、內距、間距。
// HTML 靶的 DOM 是 div.tswg-scrptm-code-block > pre > code[data-lang]，
// 框與內距由 Article.css 畫在外層 div 上；這裏若再給 pre 畫一次框，
// 每塊代碼就會套兩個框（2026-12-01 晚的實際事故）。
// 同理 chip 底色只給 :not(pre) > code，塊內代碼的底色歸 Article.css。
// blockquote 不在此列：Article.css 在同一元素上用 .tswg-scrptm-quote 接住，套不成兩層。

#let CssText(Css) = {
	Css.pairs()
		.map(Pair => Pair.at(0) + ": " + Pair.at(1) + ";")
		.join("\n")
}

#let Sheet = [
	.#Html.ArticleClass {
		background: var(\-\-tswg-scrptm-bg);
		color: var(\-\-tswg-scrptm-fg);
		font-size: var(\-\-tswg-scrptm-em);
		line-height: var(\-\-tswg-scrptm-line-height);
	}
	.#Html.ArticleClass a {
		color: var(\-\-tswg-scrptm-link);
	}
	.#Html.ArticleClass strong {
		color: var(\-\-tswg-scrptm-strong);
	}
	.#Html.ArticleClass h1,
	.#Html.ArticleClass h2,
	.#Html.ArticleClass h3,
	.#Html.ArticleClass h4,
	.#Html.ArticleClass h5,
	.#Html.ArticleClass h6 {
		color: var(\-\-tswg-scrptm-heading);
	}
	.#Html.ArticleClass :not(pre) > code {
		background: var(\-\-tswg-scrptm-inline-code-bg);
		color: var(\-\-tswg-scrptm-inline-code-fg);
	}
	.#Html.ArticleClass pre {
		overflow-x: auto;
	}
	.#Html.ArticleClass blockquote {
		background: var(\-\-tswg-scrptm-quote-bg);
		border-left: 3pt solid var(\-\-tswg-scrptm-quote-left-border);
		padding: 0.5em;
		margin: 1em 0;
	}
	.#Html.ArticleClass figcaption {
		color: var(\-\-tswg-scrptm-caption);
		font-size: 0.9em;
	}
	.#Html.ArticleClass th,
	.#Html.ArticleClass td {
		border-color: var(\-\-tswg-scrptm-table-border);
	}
	/* Article.css 在沒有主題變量的年代把下面這些值寫死了，這裡逐條接回變量。
	   同特異度、後出現者勝，故不必加 !important。 */
	.#Html.ArticleClass .tswg-scrptm-heading-num {
		color: var(\-\-tswg-scrptm-heading-num);
	}
	.#Html.ArticleClass .tswg-scrptm-heading-bar {
		color: var(\-\-tswg-scrptm-heading-bar);
	}
	.#Html.ArticleClass .tswg-scrptm-code-block {
		background: var(\-\-tswg-scrptm-code-bg);
		border-color: var(\-\-tswg-scrptm-code-border);
		color: var(\-\-tswg-scrptm-code-fg);
	}
	.#Html.ArticleClass .tswg-scrptm-code-block code {
		color: var(\-\-tswg-scrptm-code-fg);
	}
	.#Html.ArticleClass .tswg-scrptm-code-lang-label {
		color: var(\-\-tswg-scrptm-code-lang);
	}
	.#Html.ArticleClass .tswg-scrptm-quote {
		background: var(\-\-tswg-scrptm-quote-bg);
		border-left-color: var(\-\-tswg-scrptm-quote-left-border);
	}
	.#Html.ArticleClass .tswg-scrptm-term {
		border-left-color: var(\-\-tswg-scrptm-term-border);
	}
]
