// 黑色主題：庫的默認外觀，不覆蓋任何鍵。
//
// 用法（單 typ 入口，讀取方只認這一個檔）：
//   #import "@local/tsinswreng-scriptorium:0.1.0": *
//   #import "@local/tsinswreng-scriptorium:0.1.0/Themes/Black.typ": Theme
//   #show: _Show.with(theme: Theme)
//
// 派生主題寫 `(..Theme.Typst, 鍵: 新值)` 與 `(..Theme.Css, "變量": 新值)`，
// 後寫的蓋前寫的。可參考同目錄 DarkGray.typ。
#let Theme = (
	Typst: (:),
	Css: (:),
)
