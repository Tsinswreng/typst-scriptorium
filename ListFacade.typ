// 列表門面：只造語義，不管樣式。
// 目標爲 HTML 時輸出原生 list/enum（HTML 的 <ul>/<ol>/<li>），樣式交給 CSS；
// 目標爲 PDF 時同樣輸出 list/enum，樣式交給 _Show 裏的 show 規則。
// 「頂層列表」由容器把 body 的直接子項收進 list/enum；
// 項裏再嵌的裸項（沒有再包一層容器）由 _Fill 遞歸補成子列表。

#import "Theme.typ" as Theme
#import "Internal.typ": ListDepth

#let _IsItem(c) = type(c) == content and c.func() == list.item

#let _Kids(c) = if c.has("children") { c.children } else { (c,) }

// 把一段內容裏連續的子項收成子列表。kind 決定用 list 還是 enum。
// 傳回的是內容；非子項的部分原樣保留。
#let _IsGap(c) = c == [ ] or c.func() == parbreak or c.func() == linebreak

#let _Fill(kind, content) = {
	let out = ()
	let run = ()
	let gaps = ()
	for c in _Kids(content) {
		if _IsItem(c) {
			// 子項之間的空隙不算內容，收進同一個子列表。
			run.push(c)
			gaps = ()
		} else if _IsGap(c) {
			gaps.push(c)
		} else {
			if run.len() > 0 {
				let items = run.map(it => {
					let b = _Fill(kind, it.body)
					if kind == "ol" { enum.item(b) } else { list.item(b) }
				})
				out.push(if kind == "ol" { enum(..items) } else { list(..items) })
				run = ()
			}
			for g in gaps { out.push(g) }
			gaps = ()
			out.push(c)
		}
	}
	if run.len() > 0 {
		let items = run.map(it => {
			let b = _Fill(kind, it.body)
			if kind == "ol" { enum.item(b) } else { list.item(b) }
		})
		out.push(if kind == "ol" { enum(..items) } else { list(..items) })
	} else {
		for g in gaps { out.push(g) }
	}
	out.join()
}

#let _MkList(kind, body) = {
	let items = _Kids(body).filter(_IsItem).map(it => {
		let b = _Fill(kind, it.body)
		if kind == "ol" { enum.item(b) } else { list.item(b) }
	})
	if kind == "ol" { enum(..items) } else { list(..items) }
}

/// 有序列表的容器。內容裏用 `I` 寫項。
///
/// - body (content): 容器內容
/// -> content
#let Ol(body) = _MkList("ol", body)

/// 無序列表的容器。內容裏用 `I` 寫項。
///
/// - body (content): 容器內容
/// -> content
#let Ul(body) = _MkList("ul", body)

/// 列表項，形狀對齊 `auto-heading` 的 `#H[題][文]`。
///
/// - 一個參數（`I[正文]`）：正文就是這一項的內容；
/// - 兩個參數（`I[小題][正文]`）：小題獨佔首行，正文另起一行。
///
/// 這裏只造一個 `list.item`；它屬於有序還是無序，由外面的 `Ol`／`Ul` 決定。
/// 命名哲學: I 是 Item 首字母, 又是 H 後一字母。
/// -> content
#let I(..args) = {
	let p = args.pos()
	if p.len() == 1 { return list.item(p.at(0)) }
	let body = p.at(1)
	// 正文若本身就是塊級內容（例如只有子項），不要插換行與縮進，
	// 否則會在標題與子列表之間多出一行空行。
	let first = _Kids(body).find(c => not _IsGap(c))
	let blocky = first != none and (c => {
		let f2 = c.func()
		_IsItem(c) or f2 == list or f2 == enum or f2 == block or f2 == grid or f2 == table or f2 == figure or f2 == image
	})(first)
	if blocky { return list.item(p.at(0) + body) }
	// 正文另起一行，縮進對齊子列表的標記列（層級由列表渲染器暴露）。
	// 縮進要先 let 出來：直接寫 `context { ... } + body` 會把 body 一併吞進 context。
	let indent = context { h(Theme.State.get().Typst.ListIndent * (ListDepth.get() + 1)) }
	list.item(p.at(0) + linebreak() + indent + body)
}
