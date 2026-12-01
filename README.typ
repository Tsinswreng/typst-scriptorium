#import "_.typ": *
#show: _Show

#H[部署][
	先clone
	```sh
	git clone https://github.com/Tsinswreng/typst-scriptorium tsinswreng-scriptorium
	```
	
	#H[本地相對路徑引用][
		````typst
		#import "tsinswreng-scriptorium/_.typ": *
		#show: _Show
		````
	]
	
	#H[註冊成 本地包][
		註冊成 本地包 之後,
		則可不用相對路徑引用,
		保持寫法一致。
		
		以Windows爲例:
````powershell
$Repo = "tsinswreng-scriptorium" # 替換成你clone的scriptorium的絕對路徑
New-Item -ItemType Directory -Force "$env:APPDATA\typst\packages\local\tsinswreng-scriptorium" | Out-Null
New-Item -ItemType Junction -Path "$env:APPDATA\typst\packages\local\tsinswreng-scriptorium\0.1.0" -Target $Repo
````

引用本地包
````typst
#import "@local/tsinswreng-scriptorium:0.1.0": *
#show: _Show
````

	]
]







#H[主題][
	一個主題是一個 .typ 檔，裏面同時放兩份投影：`Typst` 管 PDF，`Css` 管 HTML。
	讀取方只認這一個入口，資源（例如代碼高亮用的 tmTheme）放在它旁邊。

	預置四套，選用時只改 `theme:`：

	```typ
	#import "@local/tsinswreng-scriptorium:0.1.0": *
	#show: _Show.with(theme: Themes.White)
	```

	+ `Themes.Black`：等於庫的默認外觀，不覆蓋任何鍵。
	+ `Themes.DarkGray`：派生自黑色，背景與代碼塊提亮一階。
	+ `Themes.White`：白底黑字，代碼高亮換 `LightModern.tmTheme`。
	+ `Themes.Beige`：派生自白色，暖色調紙張底。

	不寫 `theme:` 時（`#show: _Show`）仍然走默認黑色，舊文檔不必改。

	#H[自訂與派生][
		主題是記錄 `(Typst: (:), Css: (:))`。派生主題導入基礎主題，兩份投影各展開一次：

		```typ
		#import "Themes/White.typ": Theme as White
		#let Theme = (
			Typst: (: ..White.Typst, ColorBack: rgb("#f4ecd8"), ColorFore: rgb("#2b2118")),
			Css: (: ..White.Css, "--tswg-scrptm-bg": "#f4ecd8", "--tswg-scrptm-fg": "#2b2118"),
		)
		#show: _Show.with(theme: Theme)
		```

		字典展開右蓋左，故「後引入者優先」天然成立。
		別名類的值（例如 `ColorQuoteBack` 跟隨 `ColorCodeBack`）在合併之後重算，
		所以只改源頭也會跟着變。

		鍵與值在解析階段校驗：不認識的鍵、型別不是字串的 Css 值、某一靶漏寫，
		都會大聲報錯，不會靜默失效。
	]

	#H[兩份投影各管甚麼][
		+ `Typst`：顏色、字號、行距、段距、標題裝飾、代碼塊、引用塊、詞條。
		+ `Css`：鍵是 CSS 自訂屬性名（例如 `--tswg-scrptm-bg`），值就是 CSS 值。
			HTML 靶把整份變量寫在 `<article>` 的行內 `style`，故片段搬到哪個宿主都自帶主題；
			同時內嵌一份落地規則，宿主沒有 `Article.css` 也看得到背景、字色與字號。

		代碼高亮的 token 顏色不走 `Css`，它由 Typst 的 `RawTheme` 決定。
		深色主題用 `DarkModern.tmTheme`，白色與米黃用 `LightModern.tmTheme`。
	]

	#H[輔助函數怎樣拿到主題][
		列表門面 `I`、列表重造 `Render`、詞條殼 `RenderTerm`、會話 `Round` 與 `Sesn`、
		舊寫法段落 `P` 都在文檔作用域求值，拿不到 `_Show` 的參數。
		`_Show` 在開頭把解析結果寫進 `Theme.State`，這些輔助函數用 `context` 讀取。
		因此它們必須放在 `#show: _Show` 之後的正文裏；
		繞過 `_Show` 單獨使用時只會拿到默認主題。
	]

	#H[限制][
		+ tinymist 的 PDF 預覽直接反映主題。HTML 預覽要傳 `--input Target=Html`，
			否則 Typst 的導出格式與項目自訂的靶別不一致，只會看到部分樣式。
		+ 主題只負責文章局部。網站外殼（導航、頁腳、頁面底色）仍由宿主樣式表提供。
		+ `Css` 的值是手寫字符串，編輯器不會校驗 CSS 語法；寫錯只會在瀏覽器裏靜默失效。
	]
]
