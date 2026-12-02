#import "Enum/Cfg.typ" as Cfg
#import "Theme.typ" as Theme
// 列表層級標記數組（原生默認 •‣– 循環），供 _Show 的列表手動重造用。
#let ListMarkers = ([•], [‣], [–])

// 列表手動重造（PDF 靶）：首行縮進（D×縮進量）、續行頂格。
// 不用計數器/introspection——list.item 不可定位、
// show 規則裏 emit 的 counter update 對嵌套 item 讀值不可靠（均實測踩過）。
// 深度與編號路徑由遞歸參數顯式攜帶；嵌套列表靠 item 塊內的作用域 show 規則
// 接管（show 規則能穿透 styled 等包裝，手動 walk children 穿不透，已踩）。
// 2026-11-16 起合併爲單一 Render：Typst 頂層 #let 閉包互相引用非法
// （兄弟函數不論定義先後，引用對方都報 unknown variable，雙向實測），
// 舊 ListRender/EnumRender 兩函數互調，在「list 項內嵌 enum」時必炸
// （CertWeekReport/W47-1.typ 首例觸發）。
// list 與 enum 的差異（過濾目標、縮進量、標記）按 It.func() 分派；
// 編號路徑只在 enum 鏈上攜帶，list 項內的嵌套 enum 從 1 重新編號（與舊行爲一致）。
#let Render(It, Depth, Path: (), Base: none) = context {
	// 主題在文檔作用域讀不到 _Show 的參數，故經 State 取當前解析結果。
	let Cfg = Theme.State.get().Typst
	let IsEnum = It.func() == enum
	let ItemKind = if IsEnum { enum.item } else { list.item }
	// 最外層列表離頁邊一個縮進；嵌套層的起點由上一層的內容列決定。
	let RootX = if Base == none { Cfg.ListIndent } else { Base }
	let Records = It.children
		.filter(c => c.func() == ItemKind)
		.enumerate()
		.map(Pair => {
			let Item = Pair.at(1)
			let NumPath = Path + (Pair.at(0) + 1,)
			(
				Item: Item,
				NumPath: NumPath,
				Marker: if IsEnum {
					numbering("1.", ..NumPath)
				} else {
					ListMarkers.at(calc.rem(Depth - 1, ListMarkers.len()))
				},
			)
		})
	// 同層標記列取最大寬度，題目起點一致；子列表的標記列落在上一層的內容列。
	let MaxW = {
		let M = 0pt
		for R in Records {
			let W = measure(text(fill: Cfg.ColorListNum)[#R.Marker]).width
			if W > M { M = W }
		}
		M
	}
	let ContentX = RootX + MaxW + 0.5em
	Records.map(R => {
		// 傳給嵌套 enum 的編號路徑：enum 項延續自身路徑，list 項歸零。
		let ChildEnumPath = if IsEnum { R.NumPath } else { () }
		block(above: 1em, below: 1em, width: 100%)[
			// 標記用 place 畫在標記列；題目與正文段首用 first-line-indent 縮到內容列，
			// 續行自然回到左邊界（頂格）。all: true 讓 block 的第一段也縮。
			#place(dx: RootX)[#box(width: MaxW)[#text(fill: Cfg.ColorListNum)[#R.Marker]]]
			#set par(first-line-indent: (amount: ContentX, all: true), spacing: Cfg.SpacingLeading)
			#{
				show list: it => Render(it, Depth + 1, Base: ContentX)
				show enum: it => Render(it, Depth + 1, Path: ChildEnumPath, Base: ContentX)
				R.Item.body
			}
		]
	}).join()
}
