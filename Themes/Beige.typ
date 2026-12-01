// 米黃主題：基於白色主題，只換暖色調與紙張底色。
//
// 派生寫法示範：兩份投影各展開一次，右蓋左。
#import "White.typ": Theme as White

#let Theme = (
	Typst: (:
		..White.Typst,
		ColorBack: rgb("#f4ecd8"),
		ColorFore: rgb("#2b2118"),
		ColorStrong: rgb("#8a4b00"),
		ColorCodeBack: rgb("#efe4cc"),
		ColorInlineCodeBack: rgb("#e6d9bd"),
		ColorCodeBorder: rgb("#c4b08a"),
		ColorRefText: rgb("#7a5200"),
		ColorQuoteBack: rgb("#efe4cc"),
		ColorQuoteBorder: rgb("#cbb98f"),
		ColorQuoteLeftBorder: rgb("#a07c2c"),
		ColorVertBar: rgb("#9a7a30"),
		ColorHeadingNum: rgb("#3a2c1c"),
		ColorListNum: rgb("#4a3a2a"),
		FigureCaptionTextColor: luma(75),
	),
	Css: (:
		..White.Css,
		"--tswg-scrptm-bg": "#f4ecd8",
		"--tswg-scrptm-fg": "#2b2118",
		"--tswg-scrptm-strong": "#8a4b00",
		"--tswg-scrptm-link": "#7a5200",
		"--tswg-scrptm-heading": "#33261a",
		"--tswg-scrptm-caption": "#6b5b45",
		"--tswg-scrptm-code-bg": "#efe4cc",
		"--tswg-scrptm-code-fg": "#2b2118",
		"--tswg-scrptm-code-border": "#c4b08a",
		"--tswg-scrptm-inline-code-bg": "#e6d9bd",
		"--tswg-scrptm-inline-code-fg": "#2b2118",
		"--tswg-scrptm-quote-bg": "#efe4cc",
		"--tswg-scrptm-quote-border": "#cbb98f",
		"--tswg-scrptm-quote-left-border": "#a07c2c",
		"--tswg-scrptm-table-border": "#8a7757",
		"--tswg-scrptm-list-num": "#4a3a2a",
		"--tswg-scrptm-heading-num": "#3a2c1c",
		"--tswg-scrptm-heading-bar": "#9a7a30",
		"--tswg-scrptm-code-lang": "#7a5200",
		"--tswg-scrptm-term-border": "#a07c2c",
	),
)
