// Scriptorium：以 Typst 文檔入口 manifest 構建可搬運的發布副本。
// 運行形態為 .NET 10+ file-based app（dotnet run Scriptorium.cs）；
// 被含文件中的 #:package 需要 SDK 11（或 10.0.300+ 設 ExperimentalFileBasedProgramEnableTransitiveDirectives=true）。
//
// 本腳本的核心順序是：讀 manifest -> 複製項目 -> 生成文檔 -> 編譯 HTML
// -> 從 HTML 發現圖片 -> 生成圖片資產 -> 編譯 PDF -> 修正 HTML 圖片路徑
// -> 生成 Markdown -> 寫入共用 CSS 並連結 HTML。順序改動可能會讓資產或輸出失效。
//
// dotnet run Scriptorium.cs check AltNav/_Manifest.typ
// dotnet run Scriptorium.cs build AltNav/_Manifest.typ
// dotnet run Scriptorium.cs list
// dotnet run Scriptorium.cs build-all
// dotnet run Scriptorium.cs zhihu _Publish/AltNav/Main.html -o _Publish/AltNav/Main.zhihu.html --images zhihu-images.txt
// dotnet run Scriptorium.cs compile Doc.typ -o Doc.html [--root .]
//
// compile 繞過 manifest 與 _Publish：單一文檔按 -o 擴展名直出。
// .html 是自包含單文件（Article.css 與圖片全部內嵌；.gen 圖源現場編成 PNG 再內嵌）；
// .md 由同一份處理過的 HTML 轉出，圖片同樣是 data URI。--root 默認 "."，語義同 typst CLI。
//
// _Manifest.typ 有兩個 schema：V1 逐個文件列入口；V2 以目錄為單位，
// SrcDirs 是源碼樹，GeneratedDirs 是整棵由生成器產生的樹。資產和輸出規則由本腳本固定處理。
// 構建不修改源項目，所有輸出先寫入 _Publish/<Project>/ 的可運行副本。

// CsSh 負責命令列、檔案複製、目錄操作和 glob；AngleSharp 只負責解析已生成的 HTML。
// 這個邊界很重要：C# 不解析 Typst 正文，也不使用正則表達式掃描 ImgGen(...)。
#:package Tsinswreng.CsSh@0.4.0-alpha.2
#:package AngleSharp@1.7.0
#:package ReverseMarkdown@5.0.0
#:package OpenCC@0.1.0
// 腳本用不到 AOT 發布；關掉以免 restore 拉 ILCompiler 報 NU1903 漏洞警告。
#:property PublishAot=false

using AngleSharp;
using OpenCC;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Tsinswreng.CsSh;
using static Tsinswreng.CsSh.ShGlobal;
using CT = System.Threading.CancellationToken;

// 腳本全局收編爲 Scriptorium 靜態類成員：cs（file-based app）沒有 csx 的頂層變量傳播，
// 頂層語句也不能出現在會被 #:include 的文件裏，故入口與成員都住在這一個類裏。
// 入口採顯式 Main（非頂層語句）：本文件被消費者（如 _Mvn/BuildAll.cs）#:include 時，
// 消費者的頂層語句成爲唯一入口點，此 Main 由編譯器自動忽略（CS7022 警告，屬預期），
// 靜態成員照常可用——等價於 csx 版 IsEntry 守衛的「被載模式」，且無需自造判別。
static class Scriptorium {
	// 自錨取本文件所在目錄。
	// 屬性必須掛在函數自己的參數上，函數體內轉調會錨死在中間函數的文件（教訓見 AiMemory/CsxMainGuard.typ）。
	static string? SelfPath([System.Runtime.CompilerServices.CallerFilePath] string? Me = null) => Me;
	// MvnConfig 是腳本級配置，不是項目 manifest；所有可調整值只在這個類中定義一次。
	// ManifestV1 是 _Manifest.typ 中 metadata 的 label；不要把正文文件當 manifest 讀取。
	// label 和文件名也只在 MvnConfig 內定義一次。
	public static MvnConfig Config {get;} = new();
	// 全局取消令牌：原 csx 頂層變量；消費者（BuildAll）也直接用它。
	public static CT Ct {get;} = CT.None;
	// Root 固定爲本腳本所在目錄；Publish 是省略 -o 時的默認輸出根。
	// 不用 CsxDir()：實測它錨定到*入口*腳本的目錄，被 #:include 時（如 _Mvn/BuildAll.cs）
	// 會錯指到加載者所在目錄；[CallerFilePath] 錨定*聲明文件*，恆爲本倉庫根。
	public static Pth Root {get;} = FullPath(Path.GetDirectoryName(Path.GetFullPath(SelfPath()!))!);
	public static Pth Publish {get;} = Root/Config.PublishDirectoryName;
	// MVN_TYPST_PATH 可指向未加入 PATH 的便攜版 Typst；未設置時交給 PATH 查找 typst。
	public static string Typst {get;} = GetEnv(Config.TypstEnvironmentVariableName) ?? Config.DefaultTypstExecutable;
	// 讀取 Typst query 輸出的 JSON；欄位名稱保持與 metadata 一致。
	// WriteIndented 只影響發布的 manifest.json，不影響輸入 manifest 的解析。
	public static JsonSerializerOptions Json {get;} = Config.JsonSerializerOptions;

	// ── 入口分派（原 csx 入口守衛內的命令分派；Main 直接執行＝csx 的守衛 true 分支）──
	public static async Task<int> Main(string[] Args) {
		// 無參數時只顯示用法，不建立或刪除任何文件。
		// 沒有命令時不猜測用戶意圖，也不執行默認 build，避免意外修改 _Publish。
		if (Args.Length == 0) {
			Echo(Config.UsageText);
			return 2;
		}

		try {
			// 命令分派保持薄；manifest 驗證和構建流程由下方函數完成。
			if (Args[0] == Config.CheckCommand) {
				// check 只執行 Typst query 和欄位驗證，不觸碰 _Publish。
				// 這使 check 可以用於 CI 或編輯 manifest 時的快速反饋。
				var CheckPath = RequireManifestPath(Args);
				var CheckManifest = await ReadManifest(CheckPath, Ct);
				// check 只讀源項目：入口文件是否存在、目錄結構是否自洽都在這裡驗證，不碰 _Publish。
				ResolveUnits(Path.GetDirectoryName(CheckPath)!, CheckManifest);
				await Echo($"valid: {CheckPath}", Ct);
			} else if (Args[0] == Config.BuildCommand) {
				// build 構建命令列指定的單一項目；-o 給輸出根（可選，默認 Publish）。
				// Build 內部會先驗證配置，再覆寫該項目的同名構建產物。
				var BuildOptions = ParseBuildOptions(Args);
				await Build(BuildOptions.ManifestPath, BuildOptions.OutputRoot is null ? Publish : FullPath(BuildOptions.OutputRoot), Ct);
			} else if (Args[0] == Config.BuildAllCommand) {
				// _Publish 也可能包含複製的 _Manifest.typ，必須排除它們。
				// Glob 遍歷整個腳本根目錄，因此每個項目都會被獨立構建。
				foreach (var Entry in Glob(Root/$"**/{Config.ManifestFileName}")) {
					if (!IsUnder(Entry, Publish)) {
						await Build(Entry, Publish, Ct);
					}
				}
			} else if (Args[0] == Config.ListCommand) {
				// list 和 build-all 使用同一個 manifest 掃描範圍，但不產生輸出。
				// list 仍然讀取並驗證 manifest，這樣列出的項目不會包含格式錯誤的配置。
				foreach (var Entry in Glob(Root/$"**/{Config.ManifestFileName}")) {
					if (IsUnder(Entry, Publish)) {
						continue;
					}
					var Manifest = await ReadManifest(Entry, Ct);
					await Echo($"{Manifest.Id}\t{Path.GetRelativePath(Root, Entry)}", Ct);
				}
			} else if (Args[0] == Config.ZhihuCommand) {
				var Options = ParseZhihuOptions(Args);
				await RewriteHtmlForZhihu(Options.HtmlPath, Options.OutputPath, Options.ImagesPath, Ct);
			} else if (Args[0] == Config.CompileCommand) {
				// compile 不讀 manifest、不碰 _Publish：單一文檔按 -o 擴展名直出單文件 .html 或 .md。
				var Options = ParseCompileOptions(Args);
				await CompileSingle(Options, Ct);
			} else {
				throw new Exception($"unknown command: {Args[0]}");
			}
		}
		catch (Exception Error) {
			// 統一以非零狀態返回，方便命令列或上層腳本判斷構建失敗。
			await WriteError($"Mvn: {Error.Message}{Environment.NewLine}", Ct);
			return 1;
		}
		return 0;
	}

public static async Task WriteError(string Text, CT Ct) {
	await using Content Message = Text;
	await Message.CopyTo(Stderr, Ct);
}

public static ZhihuOptions ParseZhihuOptions(IList<string> Arguments) {
	// zhihu 僅接受一個來源 HTML，所有選項都必須顯式給值，避免把 URL 清單或輸出檔誤當來源。
	if (Arguments.Count != 6 || Arguments[2] != "-o" || Arguments[4] != "--images") {
		throw new Exception("usage: dotnet run Scriptorium.cs zhihu <Main.html> -o <Main.zhihu.html> --images <ImgPath>");
	}
	var HtmlPath = Path.GetFullPath(Arguments[1]);
	var OutputPath = Path.GetFullPath(Arguments[3]);
	var ImagesPath = Path.GetFullPath(Arguments[5]);
	if (HtmlPath == OutputPath) {
		throw new Exception("zhihu output path must differ from source HTML path.");
	}
	return new ZhihuOptions(HtmlPath, OutputPath, ImagesPath);
}

public static async Task RewriteHtmlForZhihu(string HtmlPath, string OutputPath, string ImagesPath, CT Ct) {
	if (!File.Exists(HtmlPath)) {
		throw new Exception($"zhihu source HTML does not exist: {HtmlPath}");
	}
	if (!File.Exists(ImagesPath)) {
		throw new Exception($"zhihu image URL list does not exist: {ImagesPath}");
	}
	var ImageUrls = (await File.ReadAllLinesAsync(ImagesPath, Ct))
		.Select(Line => Line.Trim())
		.Where(Line => Line.Length > 0)
		.ToList();
	if (ImageUrls.Count == 0) {
		throw new Exception($"zhihu image URL list is empty: {ImagesPath}");
	}
	for (var Index = 0; Index < ImageUrls.Count; Index++) {
		if (!Uri.TryCreate(ImageUrls[Index], UriKind.Absolute, out var Url)
			|| Url.Scheme != Uri.UriSchemeHttps
			|| !Url.Host.EndsWith(Config.ZhihuImageHostSuffix, StringComparison.OrdinalIgnoreCase)) {
			throw new Exception($"invalid Zhihu image URL at line {Index + 1}: {ImageUrls[Index]}");
		}
	}
	var Html = await File.ReadAllTextAsync(HtmlPath, Ct);
	var Context = BrowsingContext.New(Configuration.Default);
	var Document = await Context.OpenAsync(Requester => Requester.Content(Html), Ct);
	var Article = Document.QuerySelector(Config.HtmlArticleSelector)
		?? throw new Exception($"zhihu source HTML has no {Config.HtmlArticleSelector} element: {HtmlPath}");
	var LiftedCodeBlocks = LiftCodeBlocksOutOfLists(Article);
	// 表格單元格裏的塊級代碼要壓成行內：知乎的編輯器不接受 td 裏的 pre／div，
	// 貼上時會把整行內容提出表格之外，於是表格裏看起來缺一塊、表外又出現一次。
	var InlinedInTables = InlineCodeBlocksInTables(Article);
	var Images = Article.QuerySelectorAll("img[src]");
	if (Images.Length != ImageUrls.Count) {
		throw new Exception($"zhihu image count mismatch: HTML has {Images.Length}, URL list has {ImageUrls.Count}.");
	}
	for (var Index = 0; Index < Images.Length; Index++) {
		Images[Index].SetAttribute("src", ImageUrls[Index]);
	}
	Directory.CreateDirectory(Path.GetDirectoryName(OutputPath)!);
	await File.WriteAllTextAsync(OutputPath, Document.ToHtml(), Ct);
	await Echo($"zhihu: rewrote {Images.Length} images, lifted {LiftedCodeBlocks} code blocks, inlined {InlinedInTables} in tables -> {OutputPath}", Ct);
}

public static int InlineCodeBlocksInTables(AngleSharp.Dom.IElement Article) {
	// 單元格只能放行內內容：把 pre 換成 <code>，換行改成 <br>。
	// 代碼塊的框、底色、語言標籤在知乎表格裏本來就保不住，保住文字與換行即可。
	var Pres = Article.QuerySelectorAll("td pre, th pre").ToList();
	var Count = 0;
	foreach (var Pre in Pres) {
		var Host = Pre.ParentElement;
		var Replacement = Host is not null && Host.ClassList.Contains("tswg-scrptm-code-block") ? (AngleSharp.Dom.INode)Host : Pre;
		var Owner = Article.Owner!;
		var Code = Owner.CreateElement("code");
		var Lines = Pre.TextContent.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
		for (var Index = 0; Index < Lines.Length; Index++) {
			if (Index > 0) {
				Code.AppendChild(Owner.CreateElement("br"));
			}
			Code.AppendChild(Owner.CreateTextNode(Lines[Index]));
		}
		Replacement.Parent!.ReplaceChild(Code, Replacement);
		Count++;
	}
	return Count;
}

public static int LiftCodeBlocksOutOfLists(AngleSharp.Dom.IElement Article) {
	// 知乎不會把 li 或其他列表容器中的 pre 轉成原生代碼塊。
	// 僅處理直接位於 article 的、且後代含 pre 的列表；普通列表保持原 HTML，
	// 以保留巢狀工具清單與「簡言之」等不含代碼塊的語義和版式。
	var Lists = Article.Children
		.Where(Element => Element.LocalName is "ol" or "ul")
		.Where(Element => Element.QuerySelector("pre") is not null)
		.ToList();
	var LiftedCodeBlocks = 0;
	foreach (var List in Lists) {
		var IsOrdered = List.LocalName == "ol";
		var Start = IsOrdered && int.TryParse(List.GetAttribute("start"), out var ParsedStart) ? ParsedStart : 1;
		var Items = List.Children.Where(Element => Element.LocalName == "li").ToList();
		if (Items.Count == 0 || Items.Count != List.Children.Length) {
			throw new Exception("zhihu cannot flatten a list containing non-li children.");
		}
		for (var ItemIndex = 0; ItemIndex < Items.Count; ItemIndex++) {
			var Item = Items[ItemIndex];
			var ItemChildren = Item.ChildNodes.ToList();
			var FirstParagraph = ItemChildren.OfType<AngleSharp.Dom.IElement>()
				.FirstOrDefault(Element => Element.LocalName == "p");
			var Marker = IsOrdered ? $"{Start + ItemIndex}. " : "• ";
			if (FirstParagraph is not null) {
				FirstParagraph.InnerHtml = System.Net.WebUtility.HtmlEncode(Marker) + FirstParagraph.InnerHtml;
			} else {
				var MarkerParagraph = Article.Owner!.CreateElement("p");
				MarkerParagraph.TextContent = Marker.TrimEnd();
				Article.InsertBefore(MarkerParagraph, List);
			}
			LiftedCodeBlocks += Item.QuerySelectorAll("pre").Length;
			foreach (var Child in ItemChildren) {
				Article.InsertBefore(Child, List);
			}
		}
		List.Remove();
	}
	return LiftedCodeBlocks;
}

// ── compile：單一文檔直出，不經 manifest 與 _Publish ──

public static CompileOptions ParseCompileOptions(IList<string> Arguments) {
	// 與 zhihu 同款的嚴格位置解析：輸入、-o、輸出按固定順序，之後只允許 --root 一個可選參數。
	// --root 默認 "."，按調用時的工作目錄解析，語義與 typst CLI 的 --root 一致。
	if (Arguments.Count is not (4 or 6)) {
		throw new Exception($"usage: dotnet run Scriptorium.cs {Config.CompileCommand} <Doc{Config.TypstDocumentExtension}> -o <Out{Config.HtmlExtension}|Out{Config.MarkdownExtension}> [{Config.CompileRootOptionName} <Dir>]");
	}
	if (Arguments[2] != "-o") {
		throw new Exception("compile expects \"-o\" between the input document and the output path.");
	}
	var RootValue = ".";
	if (Arguments.Count == 6) {
		if (Arguments[4] != Config.CompileRootOptionName) {
			throw new Exception($"compile only accepts {Config.CompileRootOptionName} <Dir> as optional arguments.");
		}
		RootValue = Arguments[5];
	}
	var InputPath = Path.GetFullPath(Arguments[1]);
	var OutputPath = Path.GetFullPath(Arguments[3]);
	var RootPath = Path.GetFullPath(RootValue);
	if (!File.Exists(InputPath)) {
		throw new Exception($"compile input document does not exist: {InputPath}");
	}
	if (!InputPath.EndsWith(Config.TypstDocumentExtension, StringComparison.OrdinalIgnoreCase)) {
		throw new Exception($"compile input must be a {Config.TypstDocumentExtension} document: {InputPath}");
	}
	if (!Directory.Exists(RootPath)) {
		throw new Exception($"compile root directory does not exist: {RootPath}");
	}
	if (!IsUnder(InputPath, RootPath)) {
		throw new Exception($"compile input must stay under the root: {InputPath}");
	}
	var OutputExtension = Path.GetExtension(OutputPath).ToLowerInvariant();
	if (OutputExtension != Config.HtmlExtension && OutputExtension != Config.MarkdownExtension) {
		throw new Exception($"compile output extension must be {Config.HtmlExtension} or {Config.MarkdownExtension}: {OutputPath}");
	}
	if (string.Equals(InputPath, OutputPath, StringComparison.OrdinalIgnoreCase)) {
		throw new Exception("compile output path must differ from the input document path.");
	}
	return new CompileOptions(InputPath, OutputPath, RootPath, OutputExtension == Config.HtmlExtension);
}

public static async Task CompileSingle(CompileOptions Options, CT Ct) {
	// 順序沿用 Build 的鐵律：先編 HTML（marker 是圖片發現的唯一來源），
	// 再現場編譯 .gen 圖源、把全部 marker 圖片內嵌成 data URI，最後按擴展名分流輸出。
	var InputDirectory = Path.GetDirectoryName(Options.InputPath)!;
	var SearchBases = CompileSearchBases(InputDirectory, Options.RootPath);
	var TempHtml = Path.GetTempPath() / $"scriptorium-{Config.CompileCommand}-{Guid.NewGuid():N}{Config.HtmlExtension}";
	try {
		List<string> CompileArgs = [
			"compile", "--root", Options.RootPath, "--format", Config.HtmlFormat,
			"--features", Config.HtmlFeature,
		];
		AddTypstInputs(CompileArgs, Config.HtmlTarget);
		CompileArgs.Add(Options.InputPath);
		CompileArgs.Add(TempHtml);
		await Cmd(Typst, CompileArgs).Run(Ct);
		var Html = await File.ReadAllTextAsync(TempHtml, Ct);
		var Context = BrowsingContext.New(Configuration.Default);
		var Document = await Context.OpenAsync(Requester => Requester.Content(Html), Ct);
		var Embedded = await EmbedCompileImages(Document, SearchBases, Options.RootPath, Ct);
		Directory.CreateDirectory(Path.GetDirectoryName(Options.OutputPath)!);
		if (Options.IsHtml) {
			// 單文件 HTML 不留外部 CSS：外殼與文章內容兩份樣式都內嵌成同一個 <style>，
			// 冪等標記與 LinkHtmlStyle 同源。
			var ShellStyleContent = await File.ReadAllTextAsync(Root/Config.HtmlShellStyleSourceFileName, Ct);
			var StyleContent = await File.ReadAllTextAsync(Root/Config.HtmlStyleSourceFileName, Ct);
			EmbedHtmlStyle(Document, $"{ShellStyleContent}\n{StyleContent}");
			CenterFigureImages(Document);
			await File.WriteAllTextAsync(Options.OutputPath, Document.ToHtml(), Ct);
		} else {
			// .md 從同一份已內嵌圖片的 HTML 轉出，圖片因此同樣是 data URI。
			await Write(Options.OutputPath, ConvertArticleToMarkdown(Document, ""), Ct);
		}
		await Echo($"{Config.CompileCommand}: embedded {Embedded} images -> {Options.OutputPath}", Ct);
	} finally {
		File.Delete(TempHtml);
	}
}

public static List<string> CompileSearchBases(string InputDirectory, string RootPath) {
	// marker 與圖源的查找基準：從輸入檔目錄逐級上溯到 root（含）爲止，就近優先。
	// manifest 管線的 marker 相對「項目目錄」；compile 沒有 manifest，
	// 項目目錄可能是輸入檔所在目錄，也可能是任何一級祖先（V2 的語言目錄佈局）。
	List<string> Bases = [];
	var Current = InputDirectory;
	while (true) {
		Bases.Add(Current);
		if (string.Equals(Current, RootPath, StringComparison.OrdinalIgnoreCase)) {
			return Bases;
		}
		var Parent = Path.GetDirectoryName(Current);
		if (Parent is null || Parent == Current) {
			// 輸入檔目錄不在 root 之下屬於上游校驗漏洞；此處防無限循環。
			throw new Exception($"compile input directory is not under the root: {InputDirectory}");
		}
		Current = Parent;
	}
}

public static async Task<int> EmbedCompileImages(AngleSharp.Dom.IDocument Document, List<string> SearchBases, string RootPath, CT Ct) {
	// 發現口與 Build 相同：只認 marker class；沒有 marker 的 img 不動
	// （typst 原生 image() 的 HTML 導出自帶 data URI，本就無需處理）。
	// 去處不同：Build 改相對路徑配外部文件，這裏就地換成 base64 data URI，成單文件。
	var Cache = new Dictionary<string, string>(StringComparer.Ordinal);
	var Embedded = 0;
	foreach (var Image in Document.QuerySelectorAll(Config.HtmlImageSelector)) {
		var Marker = Image.ClassList.FirstOrDefault(Class => Class.StartsWith(Config.ImageMarkerPrefix, StringComparison.Ordinal));
		if (Marker is null) {
			continue;
		}
		var AssetPath = Marker[Config.ImageMarkerPrefix.Length..];
		// 與 Build 相同的安全邊界：marker 不得是絕對路徑、不得上穿。
		if (Path.IsPathRooted(AssetPath) || AssetPath.Contains("..", StringComparison.Ordinal)) {
			throw new Exception($"invalid HTML image asset path: {AssetPath}");
		}
		if (!Cache.TryGetValue(Marker, out var DataUri)) {
			DataUri = await BuildCompileImageDataUri(AssetPath, SearchBases, RootPath, Ct);
			Cache.Add(Marker, DataUri);
		}
		Image.SetAttribute("src", DataUri);
		Image.ClassList.Remove(Marker);
		if (string.IsNullOrWhiteSpace(Image.GetAttribute("class"))) {
			Image.RemoveAttribute("class");
		}
		Embedded++;
	}
	return Embedded;
}

public static async Task<string> BuildCompileImageDataUri(string AssetPath, List<string> SearchBases, string RootPath, CT Ct) {
	var FileName = Path.GetFileName(AssetPath);
	var AssetStem = "";
	foreach (var ImageFormat in Config.ImageFormats) {
		var Suffix = Config.ImageGeneratedAssetSuffix + "." + ImageFormat.Format;
		if (FileName.EndsWith(Suffix, StringComparison.Ordinal)) {
			AssetStem = FileName[..^Suffix.Length];
			break;
		}
	}
	if (AssetStem != "") {
		// .gen 資產：現場把圖源 .typ 編成 PNG（與 Build 的資產編譯同款 Target=Pdf 與 PPI）。
		var SourcePath = FindCompileGeneratorSource(AssetStem, SearchBases);
		if (SourcePath is not null) {
			var Format = Config.ImageFormats.FirstOrDefault(F => F.Format == Config.CompileImageFormat)
				?? throw new Exception($"compile image format '{Config.CompileImageFormat}' is not configured in ImageFormats.");
			var Bytes = await CompileImageBytes(SourcePath, RootPath, Format, Ct);
			return $"data:{ImageMime("." + Format.Format)};base64,{Convert.ToBase64String(Bytes)}";
		}
	}
	// 普通資產，或找不到圖源但盤上已有現成生成物：直接讀文件內嵌。
	var ExistingPath = FindCompileExistingAsset(AssetPath, AssetStem, SearchBases)
		?? throw new Exception($"compile cannot resolve image asset: {AssetPath}");
	var ImageBytes = await File.ReadAllBytesAsync(ExistingPath, Ct);
	return $"data:{ImageMime(Path.GetExtension(ExistingPath).ToLowerInvariant())};base64,{Convert.ToBase64String(ImageBytes)}";
}

public static string? FindCompileGeneratorSource(string AssetStem, List<string> SearchBases) {
	// 候選與 Build 的 FindGeneratorSource 同源：完整名、去項目後綴、首段。
	// 沒有 manifest 提供項目名，「_目錄名」後綴對每個上溯基準目錄都試一遍
	//（項目目錄可能是輸入檔的任何一級祖先，如 V2 的語言目錄佈局）。
	List<string> Candidates = [AssetStem + Config.TypstDocumentExtension];
	foreach (var Base in SearchBases) {
		var DirectorySuffix = "_" + Path.GetFileName(Base);
		if (AssetStem.EndsWith(DirectorySuffix, StringComparison.Ordinal)) {
			Candidates.Add(AssetStem[..^DirectorySuffix.Length] + Config.TypstDocumentExtension);
		}
	}
	Candidates.Add(AssetStem.Split('_', 2)[0] + Config.TypstDocumentExtension);
	foreach (var Candidate in Candidates.Distinct(StringComparer.Ordinal)) {
		// 候選名優先於位置：先試完整名再試降級名，與 Build 一致。
		foreach (var Base in SearchBases) {
			var Full = Base / Candidate;
			if (File.Exists(Full)) {
				return Full;
			}
		}
	}
	return null;
}

public static string? FindCompileExistingAsset(string AssetPath, string AssetStem, List<string> SearchBases) {
	// 先按 marker 原路徑找（普通圖與已預生成的 .gen.png 都走這條），
	// 再試 .gen.svg 兄弟文件（與 Build 的現成 SVG 後備同義）。
	List<string> Names = [Path.GetFileName(AssetPath)];
	if (AssetStem != "") {
		Names.Add(AssetStem + Config.ImageGeneratedAssetSuffix + "." + Config.ImageExistingVectorFormat);
	}
	// GetDirectoryName 對已驗證的相對 marker 路徑只會回 ""，不會回 null；null 合併僅安撫可空標註。
	var AssetDirectory = Path.GetDirectoryName(AssetPath) ?? "";
	foreach (var Name in Names) {
		foreach (var Base in SearchBases) {
			var Full = AssetDirectory.Length == 0 ? Base / Name : Base / AssetDirectory / Name;
			if (File.Exists(Full)) {
				return Full;
			}
		}
	}
	return null;
}

public static async Task<byte[]> CompileImageBytes(string SourcePath, string RootPath, ImageOutput Format, CT Ct) {
	// 輸出先落臨時文件再讀回，避免 PNG 二進位走 stdout 的編碼不確定性。
	var TempImage = Path.GetTempPath() / $"scriptorium-{Config.CompileCommand}-{Guid.NewGuid():N}.{Format.Format}";
	try {
		List<string> CompileArgs = [
			"compile", "--root", RootPath, "--format", Format.Format,
		];
		if (Format.Ppi is not null) {
			// 位圖 PPI 由配置決定；向量格式不添加 --ppi。
			CompileArgs.Add("--ppi");
			CompileArgs.Add(Format.Ppi.Value.ToString());
		}
		AddTypstInputs(CompileArgs, Config.PdfTarget);
		CompileArgs.Add(SourcePath);
		CompileArgs.Add(TempImage);
		await Cmd(Typst, CompileArgs).Run(Ct);
		return await File.ReadAllBytesAsync(TempImage, Ct);
	} finally {
		File.Delete(TempImage);
	}
}

public static string ImageMime(string Extension) {
	// 單文件內嵌只覆蓋常見位圖與 SVG；其他擴展在嵌入前就報錯，不猜 MIME。
	return Extension switch {
		".png" => "image/png",
		".jpg" or ".jpeg" => "image/jpeg",
		".gif" => "image/gif",
		".svg" => "image/svg+xml",
		".webp" => "image/webp",
		_ => throw new Exception($"unsupported image extension for embedding: {Extension}"),
	};
}

public static void EmbedHtmlStyle(AngleSharp.Dom.IDocument Document, string StyleContent) {
	// 與 LinkHtmlStyle 同一個冪等標記，但載體從外部 link 換成內嵌 <style>：
	// 單文件輸出必須自帶樣式，不能依賴旁邊的 _mvn.css。
	var Head = Document.Head ?? throw new Exception("HTML head is missing from typst export.");
	var StyleMarkerSelector = $"[{Config.HtmlStyleMarkerAttribute}='{Config.HtmlStyleMarkerValue}']";
	foreach (var Existing in Head.QuerySelectorAll($"style{StyleMarkerSelector}, link{StyleMarkerSelector}")) {
		Existing.Remove();
	}
	var Style = Document.CreateElement("style");
	Style.SetAttribute(Config.HtmlStyleMarkerAttribute, Config.HtmlStyleMarkerValue);
	Style.TextContent = StyleContent;
	Head.AppendChild(Style);
}

public static void CenterFigureImages(AngleSharp.Dom.IDocument Document) {
	// HTML 靶的「圖居中」原本只寫在 Article.css／site.css 的 figure{text-align:center} 裏，
	// 所以同一份 HTML 交給不帶這些樣式的宿主（原始片段、剪貼到別的站、編輯器預覽）就靠左。
	// 居中語義因此內聯到 figure 與其內的 img 上，樣式表在不在都能居中。
	// 只處理含圖片的 figure：表格 figure 不動，免得 text-align 繼承進儲存格
	// （PDF 靶的表格文字是左對齊的）。
	// 不動 DOM 結構與順序，故編號、錨點、figcaption 位置（含表格 caption 在表上方）都不受影響。
	foreach (var Figure in Document.QuerySelectorAll(Config.HtmlFigureSelector)) {
		var Images = Figure.QuerySelectorAll("img");
		if (Images.Length == 0) {
			continue;
		}
		MergeInlineStyle(Figure, Config.HtmlFigureInlineStyle);
		foreach (var Image in Images) {
			MergeInlineStyle(Image, Config.HtmlFigureImageInlineStyle);
		}
	}
}

public static void MergeInlineStyle(AngleSharp.Dom.IElement Element, string Declaration) {
	// Typst 對原生 image() 的導出已帶 style="display: block; width: …"，直接覆蓋會丟掉原值，
	// 故與既有值合併；行內樣式重複宣告時後寫的生效，本處追加在尾部。
	var Existing = Element.GetAttribute("style");
	var Merged = string.IsNullOrWhiteSpace(Existing)
		? Declaration
		: $"{Existing!.TrimEnd().TrimEnd(';')}; {Declaration}";
	Element.SetAttribute("style", Merged);
}

public static async Task CenterHtmlFigureImages(string HtmlPath, CT Ct) {
	// Build 管線的後處理入口：HTML 由 typst 直接寫檔，故在此重新解析、補樣式、寫回。
	// 與 RewriteHtmlImages 一樣只碰已生成的 HTML，不改 Typst 正文。
	var Html = await File.ReadAllTextAsync(HtmlPath, Ct);
	var Context = BrowsingContext.New(Configuration.Default);
	var Document = await Context.OpenAsync(Requester => Requester.Content(Html), Ct);
	CenterFigureImages(Document);
	await File.WriteAllTextAsync(HtmlPath, Document.ToHtml(), Ct);
}

public static string RequireManifestPath(IList<string> Arguments) {
	// 命令列路徑轉成絕對路徑；項目內相對路徑之後都以它的目錄為基準。
	// 目前只有 check 和 build 接受 manifest 參數，build-all/list 使用自動掃描。
	if (Arguments.Count < 2) {
		throw new Exception("manifest path is required for check and build.");
	}

	return Path.GetFullPath(Arguments[1]);
}

public record BuildOptions(string ManifestPath, string? OutputRoot);

public static BuildOptions ParseBuildOptions(IList<string> Arguments) {
	// build <manifest> [-o <輸出根>]；-o 相對路徑按當前工作目錄解析。
	if (Arguments.Count == 2) {
		return new BuildOptions(Path.GetFullPath(Arguments[1]), null);
	}
	if (Arguments.Count == 4 && Arguments[2] == Config.BuildOutputOptionName) {
		return new BuildOptions(Path.GetFullPath(Arguments[1]), Path.GetFullPath(Arguments[3]));
	}
	throw new Exception($"usage: dotnet run Scriptorium.cs {Config.BuildCommand} <Manifest{Config.TypstDocumentExtension}> [{Config.BuildOutputOptionName} <OutRoot>]");
}

public static void AddTypstInputs(
	List<string> Arguments,
	string Target,
	string? Lang = null,
	IReadOnlyDictionary<string, string>? Inputs = null) {
	// 所有 Typst 編譯都從同一個地方追加 Mvn 約定的輸入，避免 HTML、PDF 和圖片資產使用不同配置。
	// Target 和 Lang 都由 _Common.typ 消費；自訂 Inputs 只在文件編譯時傳入，圖片資產保持固定配置。
	Arguments.Add("--input");
	Arguments.Add($"Target={Target}");
	if (!string.IsNullOrWhiteSpace(Lang)) {
		Arguments.Add("--input");
		Arguments.Add($"Lang={Lang}");
	}
	if (Inputs is not null) {
		foreach (var Input in Inputs) {
			Arguments.Add("--input");
			Arguments.Add($"{Input.Key}={Input.Value}");
		}
	}
}

public static async Task Build(string ManifestPath, Pth OutRoot, CT Ct, bool Prepare = true) {
	// 先讀取並驗證 manifest，再覆寫構建產物，避免無效配置破壞既有發布結果。
	// OutRoot 是本次輸出根；發布副本採「鏡像自包含」布局（見 PrepareRoot 註釋），
	// 所有 Typst 編譯的 --root 統一指向 OutRoot，不再是腳本旁固定的 _Publish。
	// Prepare=false：調用者（批量並行）已統一做過公共準備，跳過以免並行同寫撞鎖。
	var Manifest = await ReadManifest(ManifestPath, Ct);
	var Project = Path.GetDirectoryName(ManifestPath)!;
	var ProjectId = Path.GetFileName(Project);
	var Output = OutRoot/Config.ArticlesDirectoryName/ProjectId;

	// ProjectId 同時是發布目錄名和 manifest.json 的 Id；兩者不一致時停止，
	// 避免同一項目被錯誤地寫入另一個發布目錄。

	if (!string.Equals(Manifest.Id, ProjectId, StringComparison.Ordinal)) {
		throw new Exception($"manifest id '{Manifest.Id}' must match project directory '{ProjectId}'.");
	}

	// V2 的入口是「目錄 + 檔名」，V1 是「相對項目根的檔名」；兩者都解析成同一份編譯清單。
	var Docs = ResolveUnits(Project, Manifest);

	// 公共準備（scriptorium 樹 + articles 聚合器）冪等可重入；並行批量時由調用者預先跑過。
	if (Prepare) {
		await PrepareRoot(OutRoot, FullPath(Path.GetDirectoryName(Project)!)/Config.CommonTypstFileName, Ct);
	}
	// 發布目錄採增量覆寫，保留使用者放入的圖片 URL 清單等非構建文件。
	// 因此來源已刪除或改名的文件不會自動從發布目錄移除，需由使用者另行明確清理。
	await Mkdir(Output, Ct);
	// 發布副本必須包含源文件和普通資產，因為 Typst 編譯時仍會按相對路徑讀取它們。
	await Cp(Project/"*", Output, new(ConflictResolution: ECpConflictResolution.Overwrite), Ct);
	// 家族A接線（多層 ../ 直連 scriptorium，源樹爲 tinymist 雙 root 兼容而設）
	// 在鏡像布局裏落點出界；只在副本裏改寫爲 root 絕對路徑，源碼不動。
	await RewriteEntryImports(Output, Ct);

	// 生成只寫入發布副本。源倉庫中的同名舊文件不會被當作自動生成結果使用。
	if (Manifest.V2 is not null) {
		// V2 以目錄為單位：整棵來源樹複製到目標樹，再按 Include/Exclude 轉換其中文件。
		await GenerateV2Dirs(Output, Manifest.V2, Ct);
	} else {
		await GenerateDocs(Output, Manifest.V1!, Ct);
	}

	// 先編譯 HTML：HTML 中的 marker 是資產發現的唯一來源。
	// HTML 編譯先於 PDF，是因為只有 HTML export 會留下可供 AngleSharp 讀取的圖片 marker。
	List<string> HtmlPaths = [];
	foreach (var Doc in Docs) {
		// Doc.Source 是發布副本內的相對 .typ 路徑；輸出文件則按入口名固定命名。
		var OutputPath = Output/$"{Doc.Name}{Config.HtmlExtension}";
		List<string> CompileArgs = [
			"compile", "--root", OutRoot, "--format", Config.HtmlFormat,
			"--features", Config.HtmlFeature,
		];
		AddTypstInputs(CompileArgs, Config.HtmlTarget, Doc.Lang, Doc.Inputs);
		CompileArgs.Add(Output/Doc.Source);
		CompileArgs.Add(OutputPath);
		// CsSh 的 Cmd 統一處理進程啟動、stdout/stderr 和取消令牌。
		await Cmd(Typst, CompileArgs).Run(Ct);
		HtmlPaths.Add(OutputPath);
	}

	// 只解析已生成的 HTML，不讀取或正則掃描任何 Typst 正文。
	foreach (var Image in DiscoverHtmlImages(HtmlPaths, Output, ProjectId)) {
		// Source 為 null 表示普通圖片；它只需要在 RewriteHtmlImages 時驗證存在。
		if (Image.Source is null) {
			continue;
		}
		foreach (var Format in Config.ImageFormats) {
			// 同一個生成源同時輸出 SVG（HTML）和 PNG（其他發布用途）。
			var Destination = Output/Image.AssetDirectory/$"{Image.Name}{Config.ImageGeneratedAssetSuffix}.{Format.Format}";
			await Mkdir(Path.GetDirectoryName(Destination)!, Ct);
			List<string> CompileArgs = [
				"compile", "--root", OutRoot, "--format", Format.Format,
			];
			if (Format.Ppi is not null) {
				// 位圖 PPI 由配置決定；SVG 等向量格式不添加 --ppi。
				CompileArgs.Add("--ppi");
				CompileArgs.Add(Format.Ppi.Value.ToString());
			}
			AddTypstInputs(CompileArgs, Config.PdfTarget);
			CompileArgs.Add(Output/Image.Source);
			CompileArgs.Add(Destination);
			await Cmd(Typst, CompileArgs).Run(Ct);
		}
	}

	// 資產就位後再編譯 PDF，因為 PDF 模式會直接讀取 image(...) 文件。
	foreach (var Doc in Docs) {
		// PDF 不使用 HTML marker；此時所有 .gen 圖片已經存在於發布副本。
		var OutputPath = Output/$"{Doc.Name}{Config.PdfExtension}";
		List<string> CompileArgs = [
			"compile", "--root", OutRoot, "--format", Config.PdfFormat,
		];
		AddTypstInputs(CompileArgs, Config.PdfTarget, Doc.Lang, Doc.Inputs);
		CompileArgs.Add(Output/Doc.Source);
		CompileArgs.Add(OutputPath);
		await Cmd(Typst, CompileArgs).Run(Ct);
	}

	// 最後把 HTML marker 改成相對 src。
	foreach (var HtmlPath in HtmlPaths) {
		// RewriteHtmlImages 必須在 Markdown 前執行，確保 Markdown 看到的是可搬運的相對路徑。
		await RewriteHtmlImages(HtmlPath, Output, Ct);
		// 居中語義內聯到 figure／img；與樣式表是否被宿主保留無關。
		// 放在 Markdown 轉換之前也無妨：ReverseMarkdown 只取屬性之外的內容。
		await CenterHtmlFigureImages(HtmlPath, Ct);
	}

	// Markdown 由現成的 ReverseMarkdown 庫從已處理 HTML 生成，不自製 HTML-to-Markdown 解析器。
	foreach (var Doc in Docs) {
		// 每個 HTML 入口都有獨立的同名 Markdown，避免多語言文檔互相覆蓋。
		await ConvertHtmlToMarkdown(
			Output/$"{Doc.Name}{Config.HtmlExtension}",
			Output/$"{Doc.Name}{Config.MarkdownExtension}",
			Ct);
	}

	// 每個項目目錄只寫一份內容 CSS 與一份獨立頁外殼 CSS；同目錄下的 HTML 以固定檔名引用。
	// 文章內容樣式是網站匯入器取用的唯一來源；外殼只給獨立 HTML 用。
	// 樣式從外部檔讀入；源檔缺失時直接失敗，避免發布出無樣式的 HTML。
	var StyleContent = await File.ReadAllTextAsync(Root/Config.HtmlStyleSourceFileName, Ct);
	await File.WriteAllTextAsync(Output/Config.HtmlStyleFileName, StyleContent, Ct);
	var ShellStyleContent = await File.ReadAllTextAsync(Root/Config.HtmlShellStyleSourceFileName, Ct);
	await File.WriteAllTextAsync(Output/Config.HtmlShellStyleFileName, ShellStyleContent, Ct);
	// CSS 僅供 HTML 引用；Markdown 不應包含發布頁樣式。
	foreach (var HtmlPath in HtmlPaths) {
		// 樣式只屬於瀏覽器 HTML；Markdown 保持純內容，方便被其他工具再次處理。
		await LinkHtmlStyle(HtmlPath, Output, Ct, Config.HtmlStyleFileName);
		await LinkHtmlStyle(HtmlPath, Output, Ct, Config.HtmlShellStyleFileName);
	}

	// 只保存項目和文檔索引，不把資產/輸出清單重新塞回 manifest。
	// 發布索引保留生成者信息，讓網站側知道每個目錄如何得到；V2 帶目錄清單，V1 帶文件清單。
	var Index = Manifest.V2 is not null
		? new PublishedIndex {
			Schema = Manifest.V2.Schema,
			Id = Manifest.Id,
			Slug = Manifest.V2.Slug,
			SrcDirs = Manifest.V2.SrcDirs,
			GeneratedDirs = Manifest.V2.GeneratedDirs,
		}
		: new PublishedIndex {
			Schema = Manifest.V1!.Schema,
			Id = Manifest.Id,
			Slug = Manifest.V1!.Slug,
			SrcDocs = Manifest.V1!.SrcDocs,
			GeneratedDocs = Manifest.V1!.GeneratedDocs,
		};
	await Write(Output/Config.PublishedManifestFileName, JsonSerializer.Serialize(Index, Json), Ct);
	await Echo($"built {Manifest.Id} -> {Output}", Ct);
}

public static async Task PrepareRoot(Pth OutRoot, Pth AggregatorSource, CT Ct) {
	// 輸出根的「鏡像自包含」準備，冪等可重入；並行批量構建時必須在任務展開前跑一次：
	// + scriptorium 整棵複製到 <OutRoot>/tsinswreng-scriptorium/，
	//   articles 聚合器寫的 ../tsinswreng-scriptorium 由此在副本裏解析成立；
	// + articles 聚合器（_Common.typ）放到 <OutRoot>/articles/，
	//   家族B文章的 ../../_Common.typ 由此成立；
	// + ArticleBase 的 ../articles/ 深度約定（PDF 圖片路徑）在同一布局下原樣成立。
	// 排除 .git（倉庫元數據不進發布副本）與 _Publish（避免默認輸出根自我嵌套複製）。
	var ScriptoriumDestination = OutRoot/Config.ScriptoriumDirectoryName;
	await Mkdir(ScriptoriumDestination, Ct);
	foreach (var Entry in Directory.EnumerateFileSystemEntries(Root)) {
		var Name = Path.GetFileName(Entry);
		if (Name is ".git" || Name == Config.PublishDirectoryName) {
			continue;
		}
		var Destination = ScriptoriumDestination/Name;
		if (Directory.Exists(Entry)) {
			await Mkdir(Destination, Ct);
			// 空目錄（如重構後的 Internal/）只保形不復製：Cp 的 glob 空匹配會拋異常。
			if (Directory.EnumerateFileSystemEntries(Entry).Any()) {
				await Cp(FullPath(Entry)/"*", Destination, new(ConflictResolution: ECpConflictResolution.Overwrite), Ct);
			}
		} else {
			await Cp(FullPath(Entry), Destination, new(ConflictResolution: ECpConflictResolution.Overwrite), Ct);
		}
	}
	if (!IsFile(AggregatorSource)) {
		throw new Exception($"articles aggregator is required: {AggregatorSource}");
	}
	var ArticlesDestination = OutRoot/Config.ArticlesDirectoryName;
	await Mkdir(ArticlesDestination, Ct);
	await Cp(AggregatorSource, ArticlesDestination/Config.CommonTypstFileName, new(ConflictResolution: ECpConflictResolution.Overwrite), Ct);
	// 家族B的聚合鏈是三層：文章 -> articles/_Common.typ -> ../_Common.typ -> ../tsinswreng-scriptorium/_.typ。
	// 前兩跳在鏡像布局裏原樣成立（articles 聚合器原樣復制即可），
	// 末跳的源版（_Mvn/_Common.typ）上穿一層出界，故輸出根的 _Common.typ 不復制源、
	// 現場生成一層直達的轉發件：#import "tsinswreng-scriptorium/_.typ": *
	await Write(OutRoot/Config.CommonTypstFileName, $"#import \"{Config.ScriptoriumDirectoryName}/_.typ\": *{Environment.NewLine}", Ct);
}

public static async Task RewriteEntryImports(Pth Output, CT Ct) {
	// 家族A：文章以多層 ../ 直連 scriptorium（源樹深度耦合接線，目前僅 alt-nav）。
	// 鏡像布局裏該相對路徑落點出界，統一改寫爲 root 絕對路徑：
	// 發布副本只有 CLI 編譯、root 恆爲 OutRoot，不存在源樹的 tinymist 雙 root 顧慮。
	// 精確匹配已知接線行，不做泛化改寫；只動發布副本裏的 .typ，源碼不動。
	var LegacyImport = "../../../../tsinswreng-scriptorium/_.typ";
	var RootAbsoluteImport = $"/{Config.ScriptoriumDirectoryName}/_.typ";
	foreach (var FilePath in Directory.EnumerateFiles(Output, "*.typ", SearchOption.AllDirectories)) {
		var Text = await File.ReadAllTextAsync(FilePath, Ct);
		if (!Text.Contains(LegacyImport, StringComparison.Ordinal)) {
			continue;
		}
		await File.WriteAllTextAsync(FilePath, Text.Replace(LegacyImport, RootAbsoluteImport), Ct);
		await Echo($"rewired entry import: {Path.GetRelativePath(Output, FilePath)}", Ct);
	}
}

public static List<ResolvedDoc> ResolveUnits(string Project, ManifestEnvelope Manifest) {
	// V1 與 V2 的入口建模方式不同，但都歸一到同一份編譯清單：
	// Name 決定產物名，Source 是發布副本內的相對 .typ 路徑，Lang 同時進 Typst 與發布索引。
	return Manifest.V2 is not null
		? ResolveV2Units(Project, Manifest.V2)
		: ResolveDocs(Project, Manifest.V1!);
}

public static List<ResolvedDoc> ResolveV2Units(string Project, ProjectManifestV2 Manifest) {
	// V2 的單位是目錄：SrcDirs 是手工維護的源碼樹，GeneratedDirs 是由生成器整棵產生的樹。
	// 這裡只驗證源項目一側；生成目錄的入口文件要等發布副本生成之後才存在。
	if (Manifest.SrcDirs.Count == 0) {
		throw new Exception("SrcDirs must declare at least one source directory");
	}
	List<ResolvedDoc> Result = [];
	var DocPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	List<string> DirPaths = [];
	// 源目錄的入口清單，供生成目錄按同名同位置繼承。
	var SourceEntries = new Dictionary<string, List<DocEntryManifest>>(StringComparer.Ordinal);
	foreach (var Dir in Manifest.SrcDirs) {
		var Path = ValidateRelativeDirectory(Dir.Path, "SrcDirs.Path");
		RegisterDirectory(DirPaths, Path, Project, true);
		if (string.IsNullOrWhiteSpace(Dir.Lang)) {
			throw new Exception($"source directory language is required: {Dir.Path}");
		}
		if (Dir.Docs.Count == 0) {
			throw new Exception($"source directory has no compile entry: {Dir.Path}");
		}
		foreach (var Entry in Dir.Docs) {
			RequireSourceFile(Project, Path, Entry.File);
			var Doc = ResolveV2Doc(Path, Dir.Lang, Entry);
			if (!DocPaths.Add(Doc.Source)) {
				throw new Exception($"duplicate compile entry: {Doc.Source}");
			}
			Result.Add(Doc);
		}
		SourceEntries.Add(Path, Dir.Docs);
	}
	foreach (var Dir in Manifest.GeneratedDirs) {
		var Path = ValidateRelativeDirectory(Dir.Path, "GeneratedDirs.Path");
		// 生成目錄會被整棵刪除再重建，所以它不能是項目根。
		RegisterDirectory(DirPaths, Path, Project, false);
		if (string.IsNullOrWhiteSpace(Dir.Lang)) {
			throw new Exception($"generated directory language is required: {Dir.Path}");
		}
		var Options = Dir.GeneratorOptions ?? throw new Exception($"GeneratorOptions is required for {Dir.Path}");
		if (!string.Equals(Dir.Generator, Config.OpenCcGeneratorName, StringComparison.OrdinalIgnoreCase)) {
			throw new Exception($"unsupported directory generator '{Dir.Generator}' for {Dir.Path}");
		}
		if (string.IsNullOrWhiteSpace(Options.Mode)) {
			throw new Exception($"GeneratorOptions.Mode is required for {Dir.Path}");
		}
		var From = ValidateRelativeDirectory(Options.From, "GeneratorOptions.From");
		if (!SourceEntries.TryGetValue(From, out var Entries)) {
			// 來源必須先聲明，故順序硬約束為「先源目錄、後生成目錄」，也允許由已聲明的生成目錄再生成。
			throw new Exception($"generated directory source must be declared before {Dir.Path}: {Options.From}");
		}
		foreach (var Entry in Entries) {
			// 生成目錄不重列入口：整棵複製來源目錄，入口清單與來源一致，含各自的 Inputs。
			RequireSourceFile(Project, From, Entry.File);
			var Doc = ResolveV2Doc(Path, Dir.Lang, Entry);
			if (!DocPaths.Add(Doc.Source)) {
				throw new Exception($"duplicate compile entry: {Doc.Source}");
			}
			Result.Add(Doc);
		}
		SourceEntries.Add(Path, Entries);
	}
	return Result;
}

public static ResolvedDoc ResolveV2Doc(string Directory, string Lang, DocEntryManifest Entry) {
	// File 相對於所屬目錄，允許子目錄；不允許絕對路徑與上穿。
	var File = ValidateRelativeFile(Entry.File, Config.TypstDocumentExtension);
	var Source = Directory.Length == 0 ? File : Directory + "/" + File;
	return new ResolvedDoc(Source[..^Config.TypstDocumentExtension.Length], Source, Lang, CopyInputs(Entry.Inputs));
}

public static void RegisterDirectory(List<string> Existing, string Dir, string Project, bool AllowRoot) {
	// 兩條目錄不得相同，也不得互相包含：生成時整棵刪掉目標樹，包含關係會刪到源文件。
	if (Dir.Length == 0 && !AllowRoot) {
		throw new Exception("generated directory must not be the project root; declare a subdirectory instead");
	}
	foreach (var Other in Existing) {
		if (string.Equals(Other, Dir, StringComparison.Ordinal)) {
			throw new Exception($"duplicate directory: {Dir}");
		}
		if (IsUnder(Project / Other, Project / Dir)
			|| IsUnder(Project / Dir, Project / Other)) {
			throw new Exception($"directories must not contain each other: {Dir} and {Other}");
		}
	}
	Existing.Add(Dir);
}

public static void RequireSourceFile(string Project, string Dir, string Doc) {
	// 源項目裡的入口文件必須真實存在；生成目錄的對應文件要到發布副本生成後才檢查。
	var Relative = ValidateRelativeFile(Doc, Config.TypstDocumentExtension);
	var Full = Dir.Length == 0 ? Project / Relative : Project / Dir / Relative;
	if (!File.Exists(Full)) {
		throw new Exception($"entry file does not exist: {Dir}/{Relative}");
	}
}

public static string ValidateRelativeDirectory(string Value, string Field) {
	// 目錄路徑會進入發布副本，禁止絕對路徑與上穿；"." 與空字串都表示項目根。
	if (string.IsNullOrWhiteSpace(Value) || Path.IsPathRooted(Value) || Value.Contains("..", StringComparison.Ordinal)) {
		throw new Exception($"invalid relative directory path in {Field}: {Value}");
	}
	var Normalized = Value.Replace('\\', '/').Trim('/');
	if (Normalized is "." or "") {
		return "";
	}
	// 同一目錄只允許一種寫法，避免 "a/b" 與 "a//b" 被當成兩棵樹。
	foreach (var Segment in Normalized.Split('/')) {
		if (Segment.Length == 0 || Segment == ".") {
			throw new Exception($"invalid relative directory path in {Field}: {Value}");
		}
	}
	return Normalized;
}

public static List<ResolvedDoc> ResolveDocs(string Project, ProjectManifest Manifest) {
	// 這裡只驗證 manifest 已列出的入口文件；其餘 .typ 文件不是文章入口。
	// 返回的列表同時驅動 HTML、PDF 和 Markdown 三種輸出，故三者入口保持完全一致。
	List<ResolvedDoc> Result = [];
	var Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	var DocumentInputs = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
	foreach (var Entry in Manifest.SrcDocs) {
		// SrcDocs 是用戶維護的源文件，必須在源項目中真實存在。
		var Source = ValidateRelativeFile(Entry.Key, Config.TypstDocumentExtension);
		var Name = Source[..^Config.TypstDocumentExtension.Length];
		var SourcePath = Path.GetFullPath(Project / Source);
		if (!File.Exists(SourcePath)) {
			throw new Exception($"source document does not exist: {Source}");
		}
		if (!Names.Add(Source)) {
			throw new Exception($"duplicate document entry: {Source}");
		}
		var Inputs = CopyInputs(Entry.Value.Inputs);
		DocumentInputs.Add(Source, Inputs);
		Result.Add(new ResolvedDoc(Name, Source, Entry.Value.Lang, Inputs));
	}
	foreach (var Entry in Manifest.GeneratedDocs) {
		// GeneratedDocs 的目標文件尚未存在於源項目；它會先由 GenerateDocs 寫入發布副本。
		var Source = ValidateRelativeFile(Entry.Key, Config.TypstDocumentExtension);
		if (!Names.Add(Source)) {
			throw new Exception($"document is listed as both source and generated: {Source}");
		}
		var Options = Entry.Value.GeneratorOptions
			?? throw new Exception($"GeneratorOptions is required for {Source}");
		var From = ValidateRelativeFile(Options.From, Config.TypstDocumentExtension);
		if (!DocumentInputs.TryGetValue(From, out var InheritedInputs)) {
			throw new Exception($"generated document input source must be declared before {Source}: {From}");
		}
		var Inputs = MergeInputs(InheritedInputs, Entry.Value.Inputs);
		DocumentInputs.Add(Source, Inputs);
		Result.Add(new ResolvedDoc(Source[..^Config.TypstDocumentExtension.Length], Source, Entry.Value.Lang, Inputs));
	}
	if (Result.Count == 0) {
		throw new Exception("manifest has no source or generated documents");
	}
	return Result;
}

public static Dictionary<string, string> CopyInputs(IReadOnlyDictionary<string, string>? Inputs) {
	// Inputs 可省略；複製後避免反序列化結果在繼承或編譯參數組裝期間被修改。
	return Inputs is null
		? new Dictionary<string, string>(StringComparer.Ordinal)
		: new Dictionary<string, string>(Inputs, StringComparer.Ordinal);
}

public static Dictionary<string, string> MergeInputs(
	IReadOnlyDictionary<string, string> InheritedInputs,
	IReadOnlyDictionary<string, string>? Inputs) {
	// GeneratedDocs 先繼承 GeneratorOptions.From 的輸入，再由自身同名鍵覆蓋。
	var Result = CopyInputs(InheritedInputs);
	if (Inputs is not null) {
		foreach (var Input in Inputs) {
			Result[Input.Key] = Input.Value;
		}
	}
	return Result;
}

public static async Task GenerateDocs(string Output, ProjectManifest Manifest, CT Ct) {
	// 所有生成器都在發布副本上運行：源項目只讀，生成結果不會污染用戶手工維護的文件。
	foreach (var Entry in Manifest.GeneratedDocs) {
		// 目前先明確限制生成器名稱，新增生成器時必須在這裡增加對應的契約。
		var Target = ValidateRelativeFile(Entry.Key, Config.TypstDocumentExtension);
		var Generator = Entry.Value.Generator;
		if (!string.Equals(Generator, Config.OpenCcGeneratorName, StringComparison.OrdinalIgnoreCase)) {
			throw new Exception($"unsupported document generator '{Generator}' for {Target}");
		}
		var Options = Entry.Value.GeneratorOptions
			?? throw new Exception($"GeneratorOptions is required for {Target}");
		// From/Mode 是生成器的最小輸入；缺少 Mode 時不採用默認值，避免悄悄生成錯誤語言。
		if (string.IsNullOrWhiteSpace(Options.Mode)) {
			throw new Exception($"GeneratorOptions.Mode is required for {Target}");
		}
		var From = ValidateRelativeFile(Options.From, Config.TypstDocumentExtension);
		var Input = Path.GetFullPath(Output / From);
		var Destination = Path.GetFullPath(Output / Target);
		// From 也必須位於發布副本內，且要在生成前已經隨項目複製過來。
		if (!IsUnder(Input, Output) || !File.Exists(Input)) {
			throw new Exception($"OpenCC source document does not exist in publish copy: {From}");
		}
		if (!IsUnder(Destination, Output)) {
			throw new Exception($"generated document escapes publish directory: {Target}");
		}
		if (string.Equals(Input, Destination, StringComparison.OrdinalIgnoreCase)) {
			throw new Exception($"generated document cannot overwrite its source: {Target}");
		}
		await Mkdir(Path.GetDirectoryName(Destination)!, Ct);
		// 讀寫都使用異步 API，並傳入同一個取消令牌，讓長文檔生成可被上層中止。
		var SourceText = await File.ReadAllTextAsync(Input, Ct);
		var ConvertedText = ConvertOpenCc(SourceText, Options.Mode, Target);
		await Write(Destination, ConvertedText, Ct);
	}
}

public static string ConvertOpenCc(string Text, string Mode, string Target) {
	// 保留 manifest 的 t2s 語義，映射到 OpenCC 的通用繁體 -> 簡體詞庫。
	// OpenCC 的轉換器以詞庫名稱選擇方向；這裡不啟動外部程序，也不依賴 pip。
	// tw/cn 用於繁轉簡，cn/tw2 用於簡轉繁並保留詞語級轉換。
	if (Mode == Config.OpenCcTraditionalToSimplifiedMode) {
		return OpenCC.OpenCC.Converter(Config.OpenCcTraditionalDictionary, Config.OpenCcSimplifiedDictionary)(Text);
	}
	if (Mode == Config.OpenCcSimplifiedToTraditionalMode) {
		return OpenCC.OpenCC.Converter(Config.OpenCcSimplifiedDictionary, Config.OpenCcTraditionalDictionaryWithPhrases)(Text);
	}
	throw new Exception($"unsupported OpenCC mode '{Mode}' for {Target}; expected {Config.OpenCcTraditionalToSimplifiedMode} or {Config.OpenCcSimplifiedToTraditionalMode}");
}

public static async Task GenerateV2Dirs(Pth Output, ProjectManifestV2 Manifest, CT Ct) {
	// 生成目錄整棵重建：先刪目標樹再複製來源樹，避免上一輪留下的舊文件混進發布結果。
	// 轉換只作用在 Include 命中且未被 Exclude 排除的文件；Mvn 不判斷文件格式，命中即當文字轉。
	foreach (var Dir in Manifest.GeneratedDirs) {
		var Options = Dir.GeneratorOptions ?? throw new Exception($"GeneratorOptions is required for {Dir.Path}");
		var Target = ValidateRelativeDirectory(Dir.Path, "GeneratedDirs.Path");
		var Source = ValidateRelativeDirectory(Options.From, "GeneratorOptions.From");
		if (Target.Length == 0) {
			throw new Exception($"generated directory must not be the project root: {Dir.Path}");
		}
		var SourceRoot = Source.Length == 0 ? Output : Output/Source;
		var TargetRoot = Output/Target;
		// 刪目錄不可逆，發布副本邊界與來源存在性在這裡再檢查一次，不依賴 manifest 階段的校驗。
		if (!IsUnder(SourceRoot, Output) || !Directory.Exists(SourceRoot)) {
			throw new Exception($"generated directory source does not exist in publish copy: {Options.From}");
		}
		if (!IsUnder(TargetRoot, Output) || IsUnder(TargetRoot, SourceRoot) || IsUnder(SourceRoot, TargetRoot)) {
			throw new Exception($"generated directory escapes or contains its source: {Dir.Path}");
		}
		if (Directory.Exists(TargetRoot)) {
			// 只清內容、不刪生成目錄本身：Windows 上只要還有一個進程（索引服務、殺毒、
			// 提權進程、殘留的掃描工具）把這個目錄當工作目錄或監視目標持有，
			// Directory.Delete 就會報 being used by another process，
			// 而且先刪子檔再失敗，等於每跑一次構建就把上次的產物清空一次。
			ClearDirectoryTree(TargetRoot);
		}
		await Mkdir(TargetRoot, Ct);
		await Cp(SourceRoot/"*", TargetRoot, new(ConflictResolution: ECpConflictResolution.Overwrite), Ct);
		var Converted = 0;
		foreach (var FilePath in Directory.EnumerateFiles(TargetRoot, "*", SearchOption.AllDirectories)) {
			var Relative = Path.GetRelativePath(TargetRoot, FilePath).Replace(Path.DirectorySeparatorChar, '/');
			if (Options.Include is not null && !Options.Include.Any(Pattern => GlobMatch(Pattern, Relative))) {
				continue;
			}
			if (Options.Exclude is not null && Options.Exclude.Any(Pattern => GlobMatch(Pattern, Relative))) {
				continue;
			}
			var Text = await File.ReadAllTextAsync(FilePath, Ct);
			await File.WriteAllTextAsync(FilePath, ConvertOpenCc(Text, Options.Mode, Relative), Ct);
			Converted++;
		}
		await Echo($"generated {Target} <- {Source} ({Converted} files converted)", Ct);
	}
}

public static void ClearDirectoryTree(string Root) {
	// 刪掉 Root 底下的所有內容，Root 本身留著。
	// 語義與 Directory.Delete(Root, true) + Mkdir(Root) 等價（不留舊檔），
	// 但不需要刪除根目錄，故不會被「有人拿着根目錄句柄」卡住。
	if (!Directory.Exists(Root)) {
		return;
	}
	foreach (var FilePath in Directory.EnumerateFiles(Root)) {
		System.IO.File.Delete(FilePath);
	}
	foreach (var Dir in Directory.EnumerateDirectories(Root)) {
		ClearDirectoryTree(Dir);
		Directory.Delete(Dir);
	}
}

public static bool GlobMatch(string Pattern, string Relative) {
	// 只支援 `**`、`*`、`?`：`*` 與 `?` 不跨 `/`，`**/` 匹配零層或多層目錄。
	// 這是檔名比對用的 glob，不用於掃描 Typst 正文，故不放寬「C# 不正則掃描正文」那條邊界。
	var Normalized = Pattern.Replace('\\', '/');
	var Builder = new StringBuilder("^");
	for (var Index = 0; Index < Normalized.Length; Index++) {
		var Character = Normalized[Index];
		if (Character == '*' && Index + 1 < Normalized.Length && Normalized[Index + 1] == '*') {
			Index++;
			if (Index + 1 < Normalized.Length && Normalized[Index + 1] == '/') {
				Index++;
				Builder.Append("(?:.*/)?");
			} else {
				Builder.Append(".*");
			}
			continue;
		}
		if (Character == '*') {
			Builder.Append("[^/]*");
			continue;
		}
		if (Character == '?') {
			Builder.Append("[^/]");
			continue;
		}
		Builder.Append(Regex.Escape(Character.ToString()));
	}
	Builder.Append('$');
	return Regex.IsMatch(Relative.Replace('\\', '/'), Builder.ToString());
}

public static async Task ConvertHtmlToMarkdown(string HtmlPath, string MarkdownPath, CT Ct) {
	// Markdown 的輸入必須是已完成 HTML 圖片重寫的文件，不能直接讀 Typst 源文件。
	var Html = await File.ReadAllTextAsync(HtmlPath, Ct);
	var Context = BrowsingContext.New(Configuration.Default);
	var Document = await Context.OpenAsync(Requester => Requester.Content(Html), Ct);
	// 只取 article 內文，避免把發布頁的容器本身寫成 Markdown 中的原始 HTML。
	await Write(MarkdownPath, ConvertArticleToMarkdown(Document, Html), Ct);
}

public static string ConvertArticleToMarkdown(AngleSharp.Dom.IDocument Document, string FallbackHtml) {
	// ReverseMarkdown 默認把 <pre> 轉成縮排純文字；開 GithubFlavored 才會輸出圍欄代碼塊。
	// 它的語言標記認的是 class="language-x"，Typst 輸出的是 data-lang="x"，轉換前補上 class。
	foreach (var Code in Document.QuerySelectorAll("pre code[data-lang]")) {
		var Lang = Code.GetAttribute("data-lang");
		if (!string.IsNullOrEmpty(Lang)) {
			Code.ClassList.Add("language-" + Lang);
		}
	}
	// 只把文章內容交給 ReverseMarkdown；外層 article 是發布頁容器，不屬於正文 Markdown。
	// Typst HTML 會包含 figure 等語義容器；跳過未知外殼，讓庫繼續轉換其中的圖片和圖注。
	var Article = Document.QuerySelector(Config.HtmlArticleSelector)?.InnerHtml
		?? Document.Body?.InnerHtml
		?? FallbackHtml;
	// ReverseMarkdown 負責 HTML 標籤、列表、代碼和圖片的轉換；本腳本不維護第二套解析器。
	var Converter = new ReverseMarkdown.Converter(new ReverseMarkdown.Config {
		UnknownTags = ReverseMarkdown.Config.UnknownTagsOption.Bypass,
		GithubFlavored = true,
	});
	return Converter.Convert(Article).TrimEnd() + Environment.NewLine;
}

public static List<HtmlImage> DiscoverHtmlImages(List<string> HtmlPaths, string Output, string ProjectId) {
	// 從 Typst 產生的 HTML 收集資產 marker。普通圖片只需驗證存在，.gen 圖片才需要找生成源。
	// 這是圖片處理的唯一發現入口：HTML 沒有 marker 的圖片不會被 C# 自行猜測或補登記。
	var Result = new Dictionary<string, HtmlImage>(StringComparer.Ordinal);
	foreach (var HtmlPath in HtmlPaths) {
		// 每份文檔都可能引用相同資產，Dictionary 用資產路徑去重跨文檔重複生成。
		var Html = File.ReadAllText(HtmlPath);
		var Context = BrowsingContext.New(Configuration.Default);
		var Document = Context.OpenAsync(Requester => Requester.Content(Html)).GetAwaiter().GetResult();
		foreach (var Image in Document.QuerySelectorAll(Config.HtmlImageSelector)) {
			// Typst image 函數輸出的 marker 放在 img.class；只讀這個受約定的 class。
			var Marker = Image.ClassList.FirstOrDefault(Class => Class.StartsWith(Config.ImageMarkerPrefix, StringComparison.Ordinal));
			if (Marker is null) {
				continue;
			}
			var AssetPath = Marker[Config.ImageMarkerPrefix.Length..];
			// marker 來自生成的 HTML，但仍要重新驗證，防止異常輸出穿越發布目錄。
			if (Path.IsPathRooted(AssetPath) || AssetPath.Contains("..", StringComparison.Ordinal)) {
				throw new Exception($"invalid HTML image asset path: {AssetPath}");
			}
			// 配置中的生成格式共同決定哪些 HTML 資產需要推斷 Typst 生成源。
			var AssetFile = BaseName(AssetPath)+"";
			var AssetStem = "";
			foreach (var Format in Config.ImageFormats) {
				var Suffix = Config.ImageGeneratedAssetSuffix + "." + Format.Format;
				if (AssetFile.EndsWith(Suffix, StringComparison.Ordinal)) {
					AssetStem = AssetFile[..^Suffix.Length];
					break;
				}
			}
			if (AssetStem == "") {
				// 普通圖片（不匹配任何配置中的生成格式）不需要推斷 Typst 生成源。
				Result.TryAdd(AssetPath, new HtmlImage(AssetPath, null, "", ""));
				continue;
			}
			var AssetDirectory = DirName(AssetPath);
			// V2 的 HTML 位於語言目錄，生成圖的來源可能就在同一個語言目錄；先在該目錄找，再回項目根找共用來源。
			var HtmlDirectory = Path.GetDirectoryName(Path.GetRelativePath(Output, HtmlPath))?.Replace(Path.DirectorySeparatorChar, '/') ?? "";
			if (HtmlDirectory == ".") {
				HtmlDirectory = "";
			}
			var Source = FindGeneratorSource(Output, HtmlDirectory, AssetStem, ProjectId);
			Result[AssetPath] = new HtmlImage(AssetPath, Source, AssetDirectory, AssetStem);
		}
	}
	return Result.Values.ToList();
}

public static string? FindGeneratorSource(string Output, string HtmlDirectory, string AssetStem, string ProjectId) {
	// 不解析 Typst 內容，只按資產文件名嘗試固定候選：完整名、去項目後綴名、首段名。
	// 例如 Keyboard_AltNav.gen.svg 依次嘗試 Keyboard_AltNav.typ、Keyboard.typ 等候選。
	List<string> Candidates = [AssetStem + Config.TypstDocumentExtension];
	var ProjectSuffix = "_" + ProjectId;
	if (AssetStem.EndsWith(ProjectSuffix, StringComparison.Ordinal)) {
		Candidates.Add(AssetStem[..^ProjectSuffix.Length] + Config.TypstDocumentExtension);
	}
	var Prefix = AssetStem.Split('_', 2)[0];
	Candidates.Add(Prefix + Config.TypstDocumentExtension);
	foreach (var Candidate in Candidates.Distinct(StringComparer.Ordinal)) {
		// 候選按優先級檢查，第一個存在的 Typst 文件就是生成圖片的入口。
		// 先看 HTML 自己所在的目錄，再看項目發布目錄根，故語言目錄裡的圖源優先於項目根的同名圖源。
		if (HtmlDirectory.Length > 0 && File.Exists(Output/HtmlDirectory/Candidate)) {
			return HtmlDirectory + "/" + Candidate;
		}
		if (File.Exists(Output/Candidate)) {
			return Candidate;
		}
	}
	var ExistingAsset = Output/Config.ImageAssetDirectoryName/(AssetStem + Config.ImageGeneratedAssetSuffix + "." + Config.ImageExistingVectorFormat);
	// 若 SVG 已由源項目提供而沒有生成源，允許其作為普通現成資產使用。
	return File.Exists(ExistingAsset)
		? null
		: throw new Exception($"cannot infer generator source for HTML asset: {AssetStem}{Config.ImageGeneratedAssetSuffix}.{Config.ImageExistingVectorFormat}");
}

public static async Task RewriteHtmlImages(string HtmlPath, string Output, CT Ct) {
	// 將 class marker 解析為項目發布目錄下的文件，並計算相對於 HTML 的 src。
	// 這一步不生成資產，只把 HTML 中的臨時協議轉成最終可搬運的文件引用。
	var Html = await File.ReadAllTextAsync(HtmlPath, Ct);
	var Context = BrowsingContext.New(Configuration.Default);
	var Document = await Context.OpenAsync(Requester => Requester.Content(Html), Ct);
	var HtmlDirectory = Path.GetDirectoryName(HtmlPath)!;
	foreach (var Image in Document.QuerySelectorAll(Config.HtmlImageSelector)) {
		// 只處理帶有 Mvn marker 的圖片，保留其他 HTML 圖片屬性和引用不變。
		var Marker = Image.ClassList.FirstOrDefault(Class => Class.StartsWith(Config.ImageMarkerPrefix, StringComparison.Ordinal));
		if (Marker is null) {
			continue;
		}
		var AssetPath = Marker[Config.ImageMarkerPrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
		var AssetAbsolutePath = Path.GetFullPath(Output / AssetPath);
		// 同時檢查路徑邊界和文件存在性，避免生成一個打開後才失效的 HTML。
		if (!IsUnder(AssetAbsolutePath, Output) || !File.Exists(AssetAbsolutePath)) {
			throw new Exception($"HTML image asset does not exist: {AssetPath}");
		}
		var Relative = Path.GetRelativePath(HtmlDirectory, AssetAbsolutePath).Replace(Path.DirectorySeparatorChar, '/');
		// HTML 使用正斜線，即使在 Windows 發布副本中也保持跨平台路徑格式。
		Image.SetAttribute("src", Relative);
		Image.ClassList.Remove(Marker);
		if (string.IsNullOrWhiteSpace(Image.GetAttribute("class"))) {
			Image.RemoveAttribute("class");
		}
	}
	await File.WriteAllTextAsync(HtmlPath, Document.ToHtml(), Ct);
}

public static async Task LinkHtmlStyle(string HtmlPath, string Output, CT Ct, string StyleFileName) {
	// 以 data-mvn-style 做冪等判斷，避免重跑腳本時重複加入 link。
	// 這裡使用 AngleSharp 修改 DOM，而不是用字串拼接插入 <link>，避免破壞 HTML 結構。
	var Html = await File.ReadAllTextAsync(HtmlPath, Ct);
	var Context = BrowsingContext.New(Configuration.Default);
	var Document = await Context.OpenAsync(Requester => Requester.Content(Html), Ct);
	var Head = Document.Head ?? throw new Exception($"HTML head is missing: {HtmlPath}");
	var StyleMarkerSelector = $"[{Config.HtmlStyleMarkerAttribute}='{StyleFileName}']";
	foreach (var InlineStyle in Head.QuerySelectorAll($"style{StyleMarkerSelector}")) {
		// 刪除舊版構建器留下的內嵌樣式；其他來源的 style 不受影響。
		InlineStyle.Remove();
	}
	var Link = Head.QuerySelector($"link{StyleMarkerSelector}") ?? Document.CreateElement("link");
	// data-mvn-style 同時是冪等標識和樣式來源標識，方便檢查發布文件。
	Link.SetAttribute(Config.HtmlStyleMarkerAttribute, StyleFileName);
	Link.SetAttribute("rel", "stylesheet");
	// CSS 只在項目發布目錄寫一份；V2 的 HTML 在語言目錄下，故 href 要用相對路徑指回那一份。
	var StylePath = Path.GetFullPath(Output / StyleFileName);
	var StyleRelative = Path.GetRelativePath(Path.GetDirectoryName(HtmlPath)!, StylePath).Replace(Path.DirectorySeparatorChar, '/');
	Link.SetAttribute("href", StyleRelative);
	if (Link.Parent is null) {
		Head.AppendChild(Link);
	}
	await File.WriteAllTextAsync(HtmlPath, Document.ToHtml(), Ct);
}

public static async Task<ManifestEnvelope> ReadManifest(string ManifestPath, CT Ct) {
	// manifest 本身也是 Typst，但只通過 Typst query 讀 metadata，不解析正文源碼。
	// 這是刻意的格式邊界：Typst 負責求值 metadata，C# 只消費 query 返回的 JSON。
	if (!File.Exists(ManifestPath) || Path.GetFileName(ManifestPath) != Config.ManifestFileName) {
		throw new Exception($"{Config.ManifestFileName} is required: {ManifestPath}");
	}
	// V1 與 V2 兩個 label 一次取出：查不到的 label 回空數組而不報錯，所以舊項目不改也能繼續構建。
	// root 指 manifest 所在目錄：Typst 要求入口必須在 root 內（root 指他處實測報
	// source file must be contained in project root）；manifest 是純 metadata、無 import。
	var Result = await Cmd(Typst, [
		"eval", Config.ManifestQueryExpression, "--in", ManifestPath,
		"--root", Path.GetDirectoryName(ManifestPath)!, "--pretty",
	], new(Ct: Ct)).Text(Ct);
	var Found = JsonSerializer.Deserialize<ManifestQueryResult>(Result.Stdout, Json)
		?? throw new Exception($"empty manifest: {ManifestPath}");
	if (Found.V1.Count > 0 && Found.V2.Count > 0) {
		throw new Exception($"manifest must not declare both {Config.ManifestLabelV1} and {Config.ManifestLabelV2}: {ManifestPath}");
	}
	if (Found.V1.Count > 1 || Found.V2.Count > 1) {
		throw new Exception($"manifest must declare exactly one metadata block: {ManifestPath}");
	}
	// Id 不從 metadata 讀取，而由 manifest 所在目錄補入，避免同一項目被寫進另一個發布目錄。
	var Id = Path.GetFileName(Path.GetDirectoryName(ManifestPath)!);
	if (Found.V2.Count == 1) {
		var Manifest = Deserialize<ProjectManifestV2>(Found.V2[0], ManifestPath);
		if (Manifest.Schema != Config.ManifestSchemaV2 || Manifest.SrcDirs.Count == 0) {
			// Schema 和至少一棵源碼樹是 V2 能理解的最低契約。
			throw new Exception($"invalid manifest: {ManifestPath}");
		}
		return new ManifestEnvelope(Manifest.Schema, Id, Manifest.Slug, null, Manifest);
	}
	if (Found.V1.Count == 1) {
		var Manifest = Deserialize<ProjectManifest>(Found.V1[0], ManifestPath);
		if (Manifest.Schema != Config.ManifestSchema || (Manifest.SrcDocs.Count == 0 && Manifest.GeneratedDocs.Count == 0)) {
			// Schema 和至少一個文檔入口是 V1 能理解的最低契約。
			throw new Exception($"invalid manifest: {ManifestPath}");
		}
		return new ManifestEnvelope(Manifest.Schema, Id, Manifest.Slug, Manifest, null);
	}
	throw new Exception($"manifest metadata not found: {ManifestPath}");
}

public static T Deserialize<T>(JsonElement Value, string ManifestPath) {
	// manifest 是手寫檔案，反序列化失敗時必須能指回是哪一份。
	return Value.Deserialize<T>(Json) ?? throw new Exception($"cannot read manifest: {ManifestPath}");
}

public static string ValidateRelativeFile(string Value, string Extension) {
	// manifest 文件路徑會進入發布副本，禁止絕對路徑、上穿目錄和錯誤擴展名。
	// 這個檢查同時覆蓋源入口、生成目標和 OpenCC 的 From 路徑。
	if (string.IsNullOrWhiteSpace(Value) || Path.IsPathRooted(Value) || Value.Contains("..", StringComparison.Ordinal)) {
		throw new Exception($"invalid relative file path: {Value}");
	}
	var Normalized = Value.Replace('\\', '/').Trim('/');
	// 統一分隔符後再做擴展名驗證，讓 manifest 在 Windows 和其他平台保持相同語義。
	if (!Normalized.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) {
		throw new Exception($"document path must end with {Extension}: {Value}");
	}
	return Normalized;
}

public static bool IsUnder(string Candidate, string Parent) {
	// 發布路徑檢查，防止 HTML marker 把 src 指向發布目錄之外。
	// 兩邊都補上目錄分隔符，避免 /publish/app2 被誤判為 /publish/app 的子路徑。
	var CandidatePath = Path.GetFullPath(Candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
	var ParentPath = Path.GetFullPath(Parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
	return CandidatePath.StartsWith(ParentPath, StringComparison.OrdinalIgnoreCase);
}

} // static class Scriptorium 結束

// MvnConfig 是腳本級配置，不是項目 manifest；它描述工具如何構建，而不是項目有哪些文檔。
// 可調整值集中在此處定義一次，流程函數只引用配置，不重複散落字面量。
sealed class MvnConfig {
	// 發布副本的根目錄名稱。
	public string PublishDirectoryName { get; } = "_Publish";
	// 發布副本需要共享的 Typst 公共文件名稱。
	public string CommonTypstFileName { get; } = "_Common.typ";
	// 公共文件旁邊的同名目錄：_Common.typ 只是聚合器，實作拆在 _Common/ 下。
	// 整個目錄都要複製，不能按副檔名挑：聚合器的 import 指着它，
	// 而目錄裏日後也可能出現非 .typ 的資源（被 read() 讀的腳本或數據檔）。
	public string CommonDirectoryName { get; } = "_Common";
	// _Common.typ 以相對路徑引用的代碼高亮主題；編譯按 _Common.typ 所在目錄解析，須隨之複製到發布根。
	public string CommonTypstThemeFileName { get; } = "DarkModern.tmTheme";
	// 发布索引文件名称。
	public string PublishedManifestFileName { get; } = "manifest.json";
	// manifest metadata 使用的 Typst label。兩種格式並存：舊項目用 V1，目錄為單位的項目用 V2。
	public string ManifestLabelV1 { get; } = "<ManifestV1>";
	public string ManifestLabelV2 { get; } = "<ManifestV2>";
	// 一次取出兩個 label 的值；Typst query 對不存在的 label 回空數組而不報錯，故兩種格式可共存。
	public string ManifestQueryExpression =>
		$"(V1: query({ManifestLabelV1}).map(it => it.value), V2: query({ManifestLabelV2}).map(it => it.value))";
	// 项目 manifest 文件名。
	public string ManifestFileName { get; } = "_Manifest.typ";
	// 当前支持的 manifest schema 版本。
	public string ManifestSchema { get; } = "1";
	public string ManifestSchemaV2 { get; } = "2";
	// manifest 和图片生成源使用的 Typst 文件扩展名。
	public string TypstDocumentExtension { get; } = ".typ";
	// 可通过环境变量覆盖 Typst 可执行文件路径的变量名。
	public string TypstEnvironmentVariableName { get; } = "MVN_TYPST_PATH";
	// 未设置环境变量时交给 PATH 查找的 Typst 命令名。
	public string DefaultTypstExecutable { get; } = "typst";
	// 命令行子命令名称。
	public string CheckCommand { get; } = "check";
	public string BuildCommand { get; } = "build";
	public string BuildAllCommand { get; } = "build-all";
	public string BuildOutputOptionName { get; } = "-o";
	// 鏡像自包含布局的固定目錄名：<OutRoot>/articles/<項目> 與整棵公共樹。
	public string ArticlesDirectoryName { get; } = "articles";
	public string ScriptoriumDirectoryName { get; } = "tsinswreng-scriptorium";
	public string ListCommand { get; } = "list";
	public string ZhihuCommand { get; } = "zhihu";
	public string CompileCommand { get; } = "compile";
	// compile 子命令的 --root 參數名；默認值 "." 按調用時的工作目錄解析。
	public string CompileRootOptionName { get; } = "--root";
	// 知乎控制台取得的圖片地址目前都位於 pic*.zhimg.com；限制 host 可及早發現複製到非 URL 資料。
	public string ZhihuImageHostSuffix { get; } = ".zhimg.com";
	// 无参数时显示的命令行用法。
	public string UsageText => $"Usage: dotnet run Scriptorium.cs <check|build|build-all|list|zhihu|compile> [Manifest{TypstDocumentExtension}] (build 可選 {BuildOutputOptionName} <OutRoot>)";
	// manifest 中声明的 OpenCC 生成器名称。
	public string OpenCcGeneratorName { get; } = "OpenCC";
	// manifest 暴露的 OpenCC 转换模式名称。
	public string OpenCcTraditionalToSimplifiedMode { get; } = "t2s";
	public string OpenCcSimplifiedToTraditionalMode { get; } = "s2t";
	// OpenCC 模式对应的词库名称；tw2 用于保留词语级繁体转换。
	public string OpenCcTraditionalDictionary { get; } = "tw";
	public string OpenCcSimplifiedDictionary { get; } = "cn";
	public string OpenCcTraditionalDictionaryWithPhrases { get; } = "tw2";
	// Typst 输出模式及其传给 _Common.typ 的 Target 值。
	public string HtmlTarget { get; } = "Html";
	public string PdfTarget { get; } = "Pdf";
	// HTML 输出所需的 Typst feature 名称。
	public string HtmlFeature { get; } = "html";
	// HTML 图片 marker 的 class 前缀。
	public string ImageMarkerPrefix { get; } = "tswg-scrptm-img-asset-";
	// 项目图片资产的相对目录名称。
	public string ImageAssetDirectoryName { get; } = "assets";
	// 生成图片文件名与源文件名之间的后缀。
	public string ImageGeneratedAssetSuffix { get; } = ".gen";
	// 未找到生成源时允许直接使用的现成向量资产格式。
	public string ImageExistingVectorFormat { get; } = "svg";
	// 生成图片的格式和位图 PPI；PPI 为空表示不传 --ppi。
	public ImageOutput[] ImageFormats { get; } = [
		new("svg", null),
		new("png", 600),
	];
	// compile 內嵌 .gen 生成圖時使用的格式；只取 ImageFormats 中同名條目的 Format 與 Ppi。
	public string CompileImageFormat { get; } = "png";
	// AngleSharp 查询带图片 marker 的 img 元素。
	public string HtmlImageSelector { get; } = "img[class]";
	// 需要内联居中語義的 figure 及其内部的 img。
	// 居中原本只由 Article.css／site.css 的 figure{text-align:center} 提供，
	// 不帶外部樣式的原始 HTML（正文片段、貼到別的站）裏圖片就靠左。
	public string HtmlFigureSelector { get; } = "figure";
	// figure 的行內樣式：text-align 讓內聯圖在無樣式時也居中；
	// text-indent 歸零是爲了擋住列表項繼承下來的首行縮進
	// （Article.css 的 li{text-indent:2em} 會穿透 figure 內層塊，把圖擠偏半個縮進）。
	public string HtmlFigureInlineStyle { get; } = "text-align: center; text-indent: 0";
	// img 的行內樣式：
	// + max-width／height 讓過寬的圖先縮到欄寬；
	//   沒有這一條，寬度大於欄寬的行內圖會從行的起點往右溢出，
	//   父元素的 text-align 對「比行盒還寬的內容」無能爲力（實測 4961px 的圖溢出右緣、
	//   左緣頂着正文左邊界，看上去就是沒居中）。樣式表裏的值本來就是這兩個。
	// + auto 外距：宿主樣式把 img 改成 display:block 時（Typst 對原生 image()
	//   的 HTML 導出本身就帶 display:block），父元素的 text-align 對塊級圖無效，
	//   只能靠自動外距居中；圖是行內時 auto 外距按 0 計算，無副作用。
	public string HtmlFigureImageInlineStyle { get; } = "max-width: 100%; height: auto; margin-left: auto; margin-right: auto";
	// Markdown 转换时保留的正文容器选择器。
	public string HtmlArticleSelector { get; } = "article";
	// 共用文章內容 CSS 檔名；同一項目的 HTML 與它位於同一發布目錄。
	public string HtmlStyleFileName { get; } = "_mvn.css";
	// 獨立 HTML 專用的頁面外殼 CSS 檔名。
	public string HtmlShellStyleFileName { get; } = "_mvn-shell.css";
	// HTML 連結樣式使用的冪等標記屬性；值用各自的 CSS 檔名。
	public string HtmlStyleMarkerAttribute { get; } = "data-mvn-style";
	public string HtmlStyleMarkerValue => HtmlStyleFileName;
	// 发布文件的格式和扩展名。
	public string HtmlFormat { get; } = "html";
	public string HtmlExtension { get; } = ".html";
	public string PdfFormat { get; } = "pdf";
	public string PdfExtension { get; } = ".pdf";
	public string MarkdownExtension { get; } = ".md";
	// 解析 Typst query 与写出发布 manifest 共用的 JSON 选项。
	public JsonSerializerOptions JsonSerializerOptions { get; } = new() {
		PropertyNameCaseInsensitive = true,
		WriteIndented = true,
	};
	// 每個項目共用的 HTML 文章內容樣式。
	// 樣式源檔放在 Typst 這邊的目錄：值要與 _Common.typ 的 PDF 靶對應，寫在 C# 字串裏看不出這層關係。
	public string HtmlStyleSourceFileName { get; } = "Article.css";
	// 獨立 HTML 發布頁的外殼樣式源檔；網站不會載入。
	public string HtmlShellStyleSourceFileName { get; } = "ArticleShell.css";
}

// Ppi 為 null 表示該格式不需要 --ppi；格式和分辨率在 Config.ImageFormats 中各配置一次。
sealed record ImageOutput(string Format, int? Ppi);

// 對應 _Manifest.typ 的 #metadata(( _Schema: "1", SrcDocs: (...), GeneratedDocs: (...) ))。
record ProjectManifest {
	// Typst metadata 使用 _Schema，Schema 屬性只提供 C# 內部較易讀的名稱。
	public string _Schema { get; init; } = "";
	public string Schema => _Schema;
	// Id 不從 JSON 讀取，而是在 ReadManifest 中由 manifest 所在項目目錄補入。
	public string Id { get; init; } = "";
	// Slug 是網站側的路徑名；構建只把它原樣帶進發布索引，不做推導。
	public string Slug { get; init; } = "";
	// 源文件由用戶維護；生成文件由腳本在發布副本中建立。
	public Dictionary<string, DocManifest> SrcDocs { get; init; } = new();
	public Dictionary<string, GeneratedDocManifest> GeneratedDocs { get; init; } = new();
}

// Typst query 一次取出兩個 label 的結果；查不到的 label 是空數組。
record ManifestQueryResult {
	public List<JsonElement> V1 { get; init; } = new();
	public List<JsonElement> V2 { get; init; } = new();
}

// 讀 manifest 的結果：與格式版本無關的部分共用，兩個版本各自保留原始區塊。
record ManifestEnvelope(
	string Schema,
	string Id,
	string Slug,
	ProjectManifest? V1,
	ProjectManifestV2? V2);

// 對應 _Manifest.typ 的 #metadata(( _Schema: "2", SrcDirs: (...), GeneratedDirs: (...) ))。
// 單位是目錄：SrcDirs 一條等於一棵源碼樹，GeneratedDirs 一條等於一棵生成出來的樹。
record ProjectManifestV2 {
	// Typst metadata 使用 _Schema；Schema 只提供 C# 內部較易讀的名稱。
	public string _Schema { get; init; } = "";
	public string Schema => _Schema;
	// Slug 是網站側的路徑名，構建只原樣帶進發布索引。
	public string Slug { get; init; } = "";
	// Id 由 ReadManifest 從 manifest 所在目錄補入，不從 JSON 讀取。
	public string Id { get; init; } = "";
	public List<SrcDirManifest> SrcDirs { get; init; } = new();
	public List<GeneratedDirManifest> GeneratedDirs { get; init; } = new();
}

// 一棵源碼樹：Path 是位置，Lang 是語言，兩者互不推導。
record SrcDirManifest {
	public string Path { get; init; } = "";
	public string Lang { get; init; } = "";
	// 每個元素是一次獨立的 typst compile。
	public List<DocEntryManifest> Docs { get; init; } = new();
	// 主入口可省略；構建不校驗它，只原樣帶進發布索引供網站側決定 index.html 用哪一篇。
	public string? EntryPoint { get; init; }
}

// 一次編譯入口：File 相對於所屬目錄，Inputs 省略即沒有額外 --input。
record DocEntryManifest {
	public string File { get; init; } = "";
	public Dictionary<string, string>? Inputs { get; init; }
}

// 一棵生成目錄：由 Generator 按 GeneratorOptions 從另一棵樹整包產生，入口清單繼承來源目錄。
record GeneratedDirManifest {
	public string Path { get; init; } = "";
	public string Lang { get; init; } = "";
	public string Generator { get; init; } = "";
	public OpenCcTreeOptions? GeneratorOptions { get; init; }
	public string? EntryPoint { get; init; }
}

// V2 的 OpenCC 選項：From 是來源目錄，Include/Exclude 是相對來源樹根的 glob。
record OpenCcTreeOptions {
	public string From { get; init; } = "";
	public string Mode { get; init; } = "";
	// 省略 Include 等於全部匹配；匹配到的文件一律當文字讀入再轉換，故不要把二進位檔寫進來。
	public List<string>? Include { get; init; }
	// Exclude 優先於 Include；null 表示不排除任何文件。
	public List<string>? Exclude { get; init; }
}

// 單個文檔入口的 metadata；Lang 同時控制 Typst 本地化與發布索引。
record DocManifest {
	// Lang 傳給 Typst 的 --input Lang=...，並保留在發布索引。
	public string Lang { get; init; } = "";
	// Inputs 可省略；每個鍵值會作為該文檔 HTML/PDF 編譯的 --input 傳給 Typst。
	public Dictionary<string, string>? Inputs { get; init; }
}

// GeneratedDocs 目前支持 OpenCC；GeneratorOptions.From 是發布副本內的 .typ 路徑。
record GeneratedDocManifest {
	// Lang 描述生成結果的語言；Generator 決定使用哪個已實現的生成器。
	public string Lang { get; init; } = "";
	public string Generator { get; init; } = "";
	// 不同生成器的選項共用這個欄位，以便將來擴展而不改 manifest 外層結構。
	public OpenCcOptions? GeneratorOptions { get; init; }
	// Inputs 可省略；它先繼承 GeneratorOptions.From 的輸入，再以自身同名鍵覆蓋。
	public Dictionary<string, string>? Inputs { get; init; }
}

record OpenCcOptions {
	// From 是發布副本內的源文件路徑，不是相對於腳本的路徑。
	public string From { get; init; } = "";
	// Mode 使用 manifest 層的 t2s/s2t 名稱，不直接暴露 OpenCC 詞庫名稱。
	public string Mode { get; init; } = "";
}

// 構建過程中解析出的文檔源文件。
// Name 用於輸出文件名，Source 用於 Typst 輸入路徑，Lang 用於後續索引。
record ResolvedDoc(
	string Name,
	string Source,
	string Lang,
	IReadOnlyDictionary<string, string> Inputs);
// HTML marker 對應的資產；Source 為 null 表示普通已存在資產。
// AssetDirectory/Name 只在需要重新編譯 .gen 圖片時使用。
record HtmlImage(string AssetPath, string? Source, string AssetDirectory, string Name);
// zhihu 命令的三個顯式文件參數；來源與輸出必須分開，避免覆寫網站用 HTML。
record ZhihuOptions(string HtmlPath, string OutputPath, string ImagesPath);
// compile 命令的顯式路徑與輸出格式；IsHtml 為 false 時輸出 Markdown。
record CompileOptions(string InputPath, string OutputPath, string RootPath, bool IsHtml);
// 發布目錄中的輕量索引，不是第二份構建配置。
// 它保留語言和生成器信息，讓發布消費者知道每個文檔如何得到。
record PublishedIndex {
	public string Schema { get; init; } = "";
	public string Id { get; init; } = "";
	// Slug 讓網站側不必從項目名推導路徑；manifest 沒寫就是空字串。
	public string Slug { get; init; } = "";
	// V1 項目帶文件清單，V2 項目帶目錄清單；未使用的一側為 null。
	public Dictionary<string, DocManifest>? SrcDocs { get; init; }
	public Dictionary<string, GeneratedDocManifest>? GeneratedDocs { get; init; }
	public List<SrcDirManifest>? SrcDirs { get; init; }
	public List<GeneratedDirManifest>? GeneratedDirs { get; init; }
}

/* 
知乎文章編寫頁,
上傳docx後
用以下代碼獲取上傳的文件地址
   const root = [...document.querySelectorAll('[contenteditable="true"]')]
     .sort((a, b) => b.querySelectorAll('img').length - a.querySelectorAll('img').length)[0];

   copy(
     [...root.querySelectorAll('img')]
       .map(img => img.dataset.originalSrc || img.src)
       .join('\n')
   );
 */