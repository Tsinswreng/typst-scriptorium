// 列表門面：只造語義，不管樣式。
// 目標爲 HTML 時輸出原生 list/enum（HTML 的 <ul>/<ol>/<li>），樣式交給 CSS；
// 目標爲 PDF 時同樣輸出 list/enum，樣式交給 _Show 裏的 show 規則。
// 「頂層列表」由容器把 body 的直接子項收進 list/enum；
// 項裏再嵌的裸項（沒有再包一層容器）由 _Fill 遞歸補成子列表。
//
// 包裝透明：容器與項正文都先攤平 sequence 再看內容。
// 這樣 `#Forward[ … #I[b] … ]` 之類的轉發包裝、以及方括號內的換行縮進，
// 都不會令項被丟棄或逃出列表。

// sequence 沒有全局變量可比較，用「造一個出來取其函數」拿身份。
#let _SeqFunc = [a#parbreak()b].func()

#let _IsItem(c) = type(c) == content and c.func() == list.item

#let _Kids(c) = if c.has("children") { c.children } else { (c,) }

// 看穿包裝：sequence 攤平成它的孩子（遞歸），其餘原樣回傳。
#let _Flatten(c) = {
	if type(c) != content { return (c,) }
	if c.func() == _SeqFunc and c.has("children") {
		let out = ()
		for x in c.children { out += _Flatten(x) }
		return out
	}
	(c,)
}

// 空隙：空白、換行、分段，以及「全空白的 sequence」。
// 包裝函數常把換行與縮進留在內容裏，不認作空隙就會多出空項。
#let _IsGap(c) = {
	if type(c) != content { return false }
	if c == [ ] { return true }
	let f = c.func()
	if f == parbreak or f == linebreak { return true }
	if f == _SeqFunc and c.has("children") { return c.children.all(_IsGap) }
	false
}

#let _Fill(kind, content) = {
	let out = ()
	let run = ()
	let gaps = ()
	for c in _Flatten(content) {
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
	let items = ()
	for c in _Flatten(body) {
		if _IsItem(c) {
			let b = _Fill(kind, c.body)
			items.push(if kind == "ol" { enum.item(b) } else { list.item(b) })
		} else if _IsGap(c) {
			// 項與項之間的空行、換行、縮進：不是內容。
		} else {
			// 容器裏的其他內容（例如 `Ok[][d]` 返回的純文字）也是這一層的一項，
			// 與原生 `list(...)` 的行爲一致。
			let b = _Fill(kind, c)
			items.push(if kind == "ol" { enum.item(b) } else { list.item(b) })
		}
	}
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
	let first = _Flatten(body).find(c => not _IsGap(c))
	let blocky = first != none and (c => {
		let f2 = c.func()
		_IsItem(c) or f2 == list or f2 == enum or f2 == block or f2 == grid or f2 == table or f2 == figure or f2 == image
	})(first)
	if blocky { return list.item(p.at(0) + body) }
	// PDF 靶：正文另起一段，段首才能喫到「首行縮進」；續行仍頂格。
	// HTML 靶維持軟換行，避免 HTML/Markdown 的段落結構改變。
	let sep = context { if target() == "html" { linebreak() } else { parbreak() } }
	list.item(p.at(0) + sep + body)
}
