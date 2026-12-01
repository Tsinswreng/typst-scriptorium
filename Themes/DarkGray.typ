// 深灰主題：基於黑色主題，只把背景與代碼塊提亮一階，文字降到柔和的近白。
//
// 派生寫法示範：兩份投影各展開一次，右蓋左。
#import "Black.typ": Theme as Black

#let Theme = (
	Typst: (:
		..Black.Typst,
		ColorBack: rgb("#2b2b2b"),
		ColorFore: rgb("#e6e6e6"),
		ColorStrong: rgb("#7fd4ff"),
		ColorCodeBack: rgb("#333333"),
		ColorInlineCodeBack: rgb("#3c3c3c"),
		ColorCodeBorder: rgb("#555555"),
		ColorQuoteBack: rgb("#333333"),
		ColorQuoteBorder: rgb("#555555"),
		ColorQuoteLeftBorder: rgb("#7fbfbf"),
		ColorRefText: rgb("#7fdddd"),
		ColorVertBar: rgb("#7fbfbf"),
		ColorHeadingNum: rgb("#d0d0d0"),
		ColorListNum: rgb("#d0d0d0"),
		FigureCaptionTextColor: luma(190),
	),
	Css: (:
		..Black.Css,
		"--tswg-scrptm-bg": "#2b2b2b",
		"--tswg-scrptm-fg": "#e6e6e6",
		"--tswg-scrptm-strong": "#7fd4ff",
		"--tswg-scrptm-link": "#7fdddd",
		"--tswg-scrptm-heading": "#f0f0f0",
		"--tswg-scrptm-caption": "#bebebe",
		"--tswg-scrptm-code-bg": "#333333",
		"--tswg-scrptm-inline-code-bg": "#3c3c3c",
		"--tswg-scrptm-code-border": "#555555",
		"--tswg-scrptm-inline-code-fg": "#f0f0f0",
		"--tswg-scrptm-quote-bg": "#333333",
		"--tswg-scrptm-quote-border": "#555555",
		"--tswg-scrptm-quote-left-border": "#7fbfbf",
		"--tswg-scrptm-table-border": "#e6e6e6",
		"--tswg-scrptm-list-num": "#d0d0d0",
		"--tswg-scrptm-heading-num": "#d0d0d0",
		"--tswg-scrptm-heading-bar": "#7fbfbf",
		"--tswg-scrptm-code-lang": "#7fdddd",
		"--tswg-scrptm-term-border": "#7fbfbf",
	),
)
