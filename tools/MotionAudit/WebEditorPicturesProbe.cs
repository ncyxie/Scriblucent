using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using System.Windows.Threading;

internal static partial class Program
{
    private static void ProbeWebEditorPictures(bool upgradeOnly = false)
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize isolated picture store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var clock = System.Diagnostics.Stopwatch.StartNew(); while (!vm.Notes.IsReady && clock.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Picture probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show(); var service = new EditorWorkspaceService(dashboard, vm);
        var previousClipboard=Clipboard.GetDataObject();
        var checks = new List<string>(); void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Brushes.CornflowerBlue, null, new Rect(0,0,1200,800)); dc.DrawEllipse(Brushes.MediumPurple, null, new Point(600,400),300,260); }
        var bitmap = new RenderTargetBitmap(1200,800,96,96,PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var bytes = new MemoryStream(); encoder.Save(bytes);
        var image = new NoteImageAttachment { Id = Guid.NewGuid(), Data = Convert.ToBase64String(bytes.ToArray()), Width = 240, Height = 160,
            WrapMode = NoteImageWrapMode.Inline, InlineAnchorOffset = 7, CaptionLabel = "Figure", CaptionText = "Original caption" };
        var flow = new FlowDocument(new Paragraph(new Run("Before \uFFFC after picture."))); flow.Blocks.Add(new Paragraph(new Run(string.Concat(Enumerable.Repeat("Text around pictures must remain readable. ", 80)))));
        using var stream = new MemoryStream(); new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, DataFormats.XamlPackage);
        var original = Convert.ToBase64String(stream.ToArray());
        var floating = new NoteImageAttachment { Id=Guid.NewGuid(),Data=image.Data,Width=220,Height=150,Left=400,Top=300,WrapMode=NoteImageWrapMode.Square };
        var note = vm.Notes.AddFromFile(new NoteDocument { Title = "Picture parity", Content = original, Images = [image,floating] });
        try
        {
            service.OpenNote(note); var window = service.Window!; window.Width = 1100; window.Height = 760; window.Left = 30; window.Top = 30;
            var session = window.Sessions.Single(s => s.Key.Id == note.Document.Id); var editor = (NoteEditorWindow)session.Editor;
            clock.Restart(); while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditorDocumentReady, "Legacy picture did not open in the web editor.");
            var surface = editor.WebEditor!; var core = surface.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            string Collisions() => Js("(() => { const images=[...document.querySelectorAll('.picture-content')].map(i=>i.getBoundingClientRect());let collisions=0;const walk=document.createTreeWalker(document.querySelector('.note-surface'),NodeFilter.SHOW_TEXT);while(walk.nextNode()){const n=walk.currentNode;if(n.parentElement.closest('.note-picture'))continue;for(let i=0;i<n.length;i++){if(!n.data[i].trim())continue;const r=new Range();r.setStart(n,i);r.setEnd(n,i+1);const b=r.getBoundingClientRect();if(b.width&&images.some(image=>b.bottom>image.top+1&&b.top<image.bottom-1&&b.right>image.left+1&&b.left<image.right-1))collisions++}}return collisions})()");
            JsonObject Doc() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON())"))!.GetValue<string>())!.AsObject();
            void Command(string action, JsonObject? attrs = null) { surface.Command("image", new JsonObject { ["action"] = action, ["id"] = image.Id.ToString(), ["attrs"] = attrs }); Pump(150); }
            Require(!session.Editor.WorkspaceDirty && window.SaveSession(session, false) && note.Document.Content == original, "Opening a picture migrated or dirtied it.");
            ((TextBox)editor.FindName("TitleTextBox")).Text = "Retitled picture";
            Require(window.SaveSession(session, false) && note.Document.Content == original, "Metadata-only save migrated a picture.");
            Pump(500);
            Require(Js("[...document.images].some(i=>i.naturalWidth>0)") == "true", "Local picture endpoint did not decode the image.");
            // A place further right than the text column shows at the column's edge; at full width it is where it was put.
            foreach (var full in new[] { false, true })
            {
                surface.Post(new JsonObject { ["type"] = "options", ["options"] = new JsonObject { ["fullWidth"] = full } }); Pump(300);
                var placement = JsonNode.Parse(JsonNode.Parse(Js($"JSON.stringify((()=>{{const root=document.querySelector('.note-surface'),r=root.getBoundingClientRect(),s=getComputedStyle(root),b=document.querySelector('[data-picture-id=\"{floating.Id}\"] .picture-box').getBoundingClientRect();return {{x:b.left-r.left-parseFloat(s.paddingLeft),y:b.top-r.top-parseFloat(s.paddingTop),column:root.clientWidth-parseFloat(s.paddingLeft)-parseFloat(s.paddingRight)}}}})())"))!.GetValue<string>())!;
                Require(Math.Abs((double)placement["x"]! - Math.Min(floating.Left, (double)placement["column"]! - floating.Width)) < 1 && Math.Abs((double)placement["y"]! - floating.Top) < 1, $"Legacy floating picture moved (full width {full}): {placement}");
            }
            surface.Post(new JsonObject { ["type"] = "options", ["options"] = new JsonObject { ["fullWidth"] = false } }); Pump(300);
            Pass("legacy inline image and caption open; local bounded decoding; opening/metadata saves retain original bytes");
            if (upgradeOnly) { VerifyOlderPictureNote(vm, service, (JsonObject)ScribDocImages.Nodes(Doc()).First()["attrs"]!.DeepClone(), Pass); return; }
            Command("update", new JsonObject { ["width"] = 300, ["height"] = 200 });
            Require(window.SaveSession(session, false) && note.Document.ContentFormat == ScribDoc.Format, "Picture resize did not migrate safely.");
            Require(note.Document.EditHistory.Any(h => h.Content == original && h.Images?.Any(i=>i.Id==image.Id)==true), "Original picture/history metadata was not preserved.");
            var saved = note.Document.Content;
            surface.Command("undo"); Pump(150); surface.Command("redo"); Pump(150);
            Require(window.SaveSession(session, false) && note.Document.Content == saved, "Picture undo/redo did not round-trip.");
            Pass("picture edit migrates once, preserves source history and restores through undo/redo");
            var file = note.Document.Images.First(i=>i.Id==image.Id).DataFilePath;
            foreach (var wrap in new[] { "inline", "square", "topBottom", "inFront" })
            {
                var a = ScribDocImages.Attributes(new NoteImageAttachment { Id = image.Id, Width = 220, Height = 150 }, file);
                a["wrap"] = wrap; a["offsetX"] = 120; a["offsetY"] = 90;
                var doc = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = a },
                    new JsonObject { ["type"] = "text", ["text"] = string.Concat(Enumerable.Repeat("Words flow around the picture and all remain visible. ", 90)) }) }]);
                surface.Command("replaceDocument", new JsonObject { ["doc"] = doc }); Pump(250);
                if (wrap is "square" or "topBottom")
                {
                    var collisions = Js("(() => { const image=document.querySelector('.picture-content').getBoundingClientRect();let collisions=0;const walk=document.createTreeWalker(document.querySelector('.note-surface'),NodeFilter.SHOW_TEXT);while(walk.nextNode()){const n=walk.currentNode;if(n.parentElement.closest('.note-picture'))continue;for(let i=0;i<n.length;i++){if(!n.data[i].trim())continue;const r=new Range();r.setStart(n,i);r.setEnd(n,i+1);const b=r.getBoundingClientRect();if(b.width&&b.bottom>image.top+1&&b.top<image.bottom-1&&b.right>image.left+1&&b.left<image.right-1)collisions++}}return collisions})()");
                    Require(collisions == "0", wrap + " left text under the picture: " + collisions);
                }
                Require(ScribDocImages.Nodes(Doc()).Count() == 1, "Wrap mode lost its picture.");
            }
            Pass("all four wrap modes; every character clears Square and Top/Bottom pictures");
            var unwrapped=Doc();unwrapped["content"]![0]!["content"]![1]!["text"]=string.Join("\n",Enumerable.Range(0,24).Select(i=>"Line "+i+" "+string.Concat(Enumerable.Repeat("Words across the line. ",35))));
            surface.Command("replaceDocument",new JsonObject { ["doc"]=unwrapped });
            surface.Post(new JsonObject { ["type"]="options",["options"]=new JsonObject { ["fullWidth"]=true } });Pump(100);
            foreach(var mode in new[]{"square","topBottom"}) {
                Command("update",new JsonObject { ["wrap"]=mode });Pump(150);
                Require(double.Parse(Js("document.querySelector('.note-surface').clientWidth"))<200000,"Unwrapped picture layout expanded without settling.");
                var settled=Js("document.querySelector('.note-surface').clientWidth");Pump(150);
                Require(settled==Js("document.querySelector('.note-surface').clientWidth"),"Unwrapped layout kept changing its width.");
                Require(Collisions()=="0","Unwrapped text remained under a "+mode+" picture.");
            }
            surface.Post(new JsonObject { ["type"]="options",["options"]=new JsonObject { ["fullWidth"]=false } });Pump(150);
            Pass("wrapping modes with word wrap disabled settle without intrinsic-width loops");
            var stacked = Doc(); var firstPicture = ScribDocImages.Nodes(stacked).Single()["attrs"]!.AsObject();
            firstPicture["wrap"] = "square"; firstPicture["offsetX"] = 120; firstPicture["offsetY"] = 90;
            firstPicture["caption"] = new JsonObject { ["label"]="Figure",["text"]="First",["numbering"]=0,["position"]=0,["separator"]=": ",["excludeLabel"]=false };
            var secondPicture = (JsonObject)firstPicture.DeepClone(); secondPicture["mediaId"] = Guid.NewGuid().ToString();
            secondPicture["offsetX"] = 300; secondPicture["offsetY"] = 120; secondPicture["caption"]!["text"] = "Second";
            stacked["content"]![0]!["content"]!.AsArray().Insert(1,new JsonObject { ["type"]="image",["attrs"]=secondPicture });
            surface.Command("replaceDocument",new JsonObject { ["doc"]=stacked }); Pump(250);
            Require(Js("[...document.querySelectorAll('.note-picture')].every(p=>{const b=p.querySelector('.picture-box').getBoundingClientRect(),r=p.closest('p').getBoundingClientRect(),a=scriblucent.editor().getJSON().content[0].content.find(n=>n.type==='image'&&n.attrs.mediaId===p.dataset.pictureId).attrs;return Math.abs(b.left-r.left-a.offsetX)<1&&Math.abs(b.top-r.top-a.offsetY)<1})") == "true", "Overlapping pictures moved away from their paragraph offsets.");
            Require(Js("[...document.querySelectorAll('.picture-caption')].map(c=>c.textContent).join('|')") == "\"Figure 1: First|Figure 2: Second\"", "Captions did not number by visual order.");
            Require(Collisions()=="0","Overlapping pictures left text inside their exclusion area.");
            var preferred=ScribDoc.Serialize(Doc());window.Width=650;Pump(200);
            Require(Js("[...document.querySelectorAll('.picture-content')].every(i=>i.getBoundingClientRect().right<=document.querySelector('#editor').getBoundingClientRect().right-8)")=="true","Pictures did not fit a narrow editor viewport.");
            window.Width=1100;Pump(200);Require(ScribDoc.Serialize(Doc())==preferred,"Viewport fitting changed authored picture sizes or offsets.");
            Pass("overlapping pictures keep their exact offsets and captions number by visual order");
            Command("update", new JsonObject { ["wrap"] = "square", ["offsetX"] = 30, ["offsetY"] = 20 });
            Js("scriblucent.editor().commands.setNodeSelection(1)"); Pump(120);
            var rectJson = JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify((()=>{const r=document.querySelector('.handle-BR').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})())"))!.GetValue<string>())!;
            double x = (double)rectJson["x"]!, y = (double)rectJson["y"]!;
            void Mouse(string type, double mx, double my, bool pressed) => Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", new JsonObject
                { ["type"] = type, ["x"] = mx, ["y"] = my, ["button"] = "left", ["buttons"] = pressed ? 1 : 0, ["clickCount"] = 1 }.ToJsonString()));
            Mouse("mousePressed",x,y,true); Mouse("mouseMoved",x+80,y+60,true); Pump(150); Mouse("mouseReleased",x+80,y+60,false); Pump(200);
            Require(ScribDoc.Number(ScribDocImages.Nodes(Doc()).First(n=>ScribDoc.Text(n["attrs"]?["mediaId"])==image.Id.ToString())["attrs"]?["width"]) > 250, "Real pointer resize did not resize the picture.");
            Pass("real pointer capture and resize; picture selection remains attached");
            var beforeCancel = ScribDoc.Serialize(Doc());
            var selectedRect = JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify((()=>{const r=document.querySelector('.handle-BR').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})())"))!.GetValue<string>())!;
            x=(double)selectedRect["x"]!;y=(double)selectedRect["y"]!;
            Mouse("mousePressed",x,y,true);Mouse("mouseMoved",x+40,y+30,true);Pump(100);
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent","{\"type\":\"rawKeyDown\",\"key\":\"Escape\",\"code\":\"Escape\",\"windowsVirtualKeyCode\":27}"));
            Mouse("mouseReleased",x+40,y+30,false);Pump(100);
            Require(ScribDoc.Serialize(Doc())==beforeCancel,"Escape committed a partial picture gesture.");
            Pass("Escape cancels a gesture without a document or history change");
            var dialogTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(50) };
            dialogTimer.Tick+=(_,_)=> {
                if (_app.Windows.OfType<InsertCaptionDialog>().FirstOrDefault() is not { } dialog) return;
                dialogTimer.Stop(); ((TextBox)dialog.FindName("CaptionTextBox")).Text="Caption edited in native dialog";
                typeof(InsertCaptionDialog).GetMethod("Ok_Click",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(dialog,[null,new RoutedEventArgs()]);
            };
            dialogTimer.Start();
            Js($"window.chrome.webview.postMessage({{type:'imageAction',action:'caption',id:'{image.Id}'}})");
            Pump(1000);dialogTimer.Stop();
            Require(ScribDocImages.Nodes(Doc()).Any(n=>ScribDoc.Text(n["attrs"]?["caption"]?["text"])=="Caption edited in native dialog"),"Native caption dialog did not update the browser picture.");
            var beforePaint=ScribDoc.Serialize(Doc());
            var paintOpened=false;
            var paintTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(100) };
            paintTimer.Tick+=(_,_)=> { if (_app.Windows.OfType<SketchDialog>().FirstOrDefault() is { } dialog) { paintOpened=true;paintTimer.Stop();dialog.Close(); } };
            paintTimer.Start(); Js($"window.chrome.webview.postMessage({{type:'imageAction',action:'paint',id:'{image.Id}'}})");Pump(1000);paintTimer.Stop();
            Require(paintOpened && ScribDoc.Serialize(Doc())==beforePaint,"Native Paint did not open and cancel without changes.");
            Pass("native caption dialog edits the picture; native Paint opens and cancels without changes");
            void Key(string key,string code,int vk,int modifiers=0) {
                foreach(var type in new[]{"rawKeyDown","keyUp"})Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",new JsonObject { ["type"]=type,["key"]=key,["code"]=code,["windowsVirtualKeyCode"]=vk,["modifiers"]=modifiers }.ToJsonString()));Pump(250);
            }
            Js("(()=>{let at=0;scriblucent.editor().state.doc.descendants((n,p)=>{if(n.type.name==='image'&&!at)at=p});scriblucent.editor().commands.setNodeSelection(at)})()");Pump(100);
            Key("c","KeyC",67,2);Require(Clipboard.ContainsImage()&&Clipboard.ContainsData("Scriblucent.Picture"),"Picture copy did not provide bitmap and lossless app formats.");
            var count=ScribDocImages.Nodes(Doc()).Count();Key("v","KeyV",86,2);Pump(350);
            Require(ScribDocImages.Nodes(Doc()).Count()==count+1,"Clipboard picture did not paste.");
            var pasted=ScribDocImages.Nodes(Doc()).Select(n=>ScribDoc.Text(n["attrs"]?["mediaId"])).ToArray();Require(pasted.Distinct().Count()==pasted.Length,"Pasted pictures reused an existing identity.");
            Key("x","KeyX",88,2);Require(ScribDocImages.Nodes(Doc()).Count()==count,"Picture cut did not remove the copied selection.");
            surface.Command("undo");Pump(150);Require(ScribDocImages.Nodes(Doc()).Count()==count+1,"Picture cut did not undo.");
            Pass("real clipboard copy, paste with fresh identity, cut and undo");
            var gestureDoc = ScribDoc.Doc(Enumerable.Range(0,8).Select(i=>(JsonNode)new JsonObject { ["type"]="paragraph",["content"]=new JsonArray(new JsonObject { ["type"]="text",["text"]=$"Paragraph {i}. "+string.Concat(Enumerable.Repeat("Words flow beside the picture. ",12)) }) }).ToArray());
            var dragAttrs=ScribDocImages.Attributes(new NoteImageAttachment { Id=image.Id,Width=180,Height=120,WrapMode=NoteImageWrapMode.Inline },file);
            gestureDoc["content"]![0]!["content"]!.AsArray().Insert(0,new JsonObject { ["type"]="image",["attrs"]=dragAttrs });
            surface.Command("replaceDocument",new JsonObject { ["doc"]=gestureDoc });Pump(200);
            double[] Point(string selector,double dx=0,double dy=0) {
                var point=JsonNode.Parse(JsonNode.Parse(Js($"JSON.stringify((()=>{{const r=document.querySelector({System.Text.Json.JsonSerializer.Serialize(selector)}).getBoundingClientRect();return [r.left+{dx.ToString(System.Globalization.CultureInfo.InvariantCulture)},r.top+{dy.ToString(System.Globalization.CultureInfo.InvariantCulture)}]}})())"))!.GetValue<string>())!.AsArray();
                return [(double)point[0]!, (double)point[1]!];
            }
            var start=Point(".picture-content",60,60);var target=Point(".note-surface p:nth-of-type(2)",30,8);
            Mouse("mousePressed",start[0],start[1],true);Mouse("mouseMoved",target[0],target[1],true);Pump(220);
            Require(Js("!!document.querySelector('.picture-drag-ghost')")=="true","Inline picture drag did not retain flow with a pointer ghost.");
            Require(Js("!!document.querySelector('.picture-drop-marker')")=="true","Inline picture drag lost its text insertion marker.");
            Require(Js("(() => { const m = document.querySelector('.picture-drop-marker').getBoundingClientRect(), g = document.querySelector('.picture-drag-ghost').getBoundingClientRect(); return g.width <= 90 && g.left > m.right; })()")=="true","Inline picture drag thumbnail overlaps the drop marker.");
            File.WriteAllBytes(Path.Combine(_output, "pictures-inline-drag.png"), Convert.FromBase64String(
                JsonNode.Parse(Wait(core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            var beforeSelf=Point(".picture-content",5,60);
            Mouse("mouseMoved",beforeSelf[0],beforeSelf[1],true);Pump(220);
            File.WriteAllBytes(Path.Combine(_output, "pictures-inline-drag-front.png"), Convert.FromBase64String(
                JsonNode.Parse(Wait(core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            Mouse("mouseMoved",target[0],target[1],true);Pump(120);
            Mouse("mouseReleased",target[0],target[1],false);Pump(180);
            Require(Js("!document.querySelector('.picture-drag-ghost') && [...document.querySelectorAll('.picture-box')].every(b=>!b.style.opacity)")=="true","Inline picture drag left stale chrome or dimming.");
            Require(!ScribDocImages.Nodes(Doc()["content"]![0]).Any() && ScribDocImages.Nodes(Doc()).Count()==1,"Inline picture did not move to its target paragraph.");
            Command("update",new JsonObject { ["wrap"]="square",["offsetX"]=30,["offsetY"]=50 });
            var beforeMove=ScribDoc.Serialize(Doc());start=Point(".picture-content",60,60);target=Point(".note-surface p:nth-of-type(3)",250,65);
            Mouse("mousePressed",start[0],start[1],true);Mouse("mouseMoved",target[0],target[1],true);Pump(150);
            Require(Collisions()=="0","Live floating-picture drag left text underneath the picture.");
            Require(Js("!document.querySelector('.picture-drop-marker')")=="true","Floating picture drag still shows a paragraph placement marker.");
            Mouse("mouseReleased",target[0],target[1],false);Pump(200);
            Require(ScribDoc.Serialize(Doc())!=beforeMove && Collisions()=="0","Floating-picture drop did not reanchor with readable text.");
            Pass("real inline and floating drags preserve flow, reattach paragraphs and clean up the pointer ghost");
            VerifyFollowingPictures(surface, dragAttrs, Pass);
            var cellAttrs=(JsonObject)dragAttrs.DeepClone();cellAttrs["wrap"]="square";cellAttrs["offsetX"]=10;cellAttrs["offsetY"]=30;
            var cellParagraph = new JsonObject { ["type"]="paragraph",["content"]=new JsonArray(new JsonObject { ["type"]="image",["attrs"]=cellAttrs },
                new JsonObject { ["type"]="text",["text"]=string.Concat(Enumerable.Repeat("Cell text stays readable. ",30)) }) };
            var cell = new JsonObject { ["type"]="tableCell",["attrs"]=new JsonObject { ["colwidth"]=new JsonArray(360) },["content"]=new JsonArray(cellParagraph) };
            var table = new JsonObject { ["type"]="table",["content"]=new JsonArray(new JsonObject { ["type"]="tableRow",["content"]=new JsonArray(cell) }) };
            surface.Command("replaceDocument",new JsonObject { ["doc"]=ScribDoc.Doc([table]) });Pump(250);
            Require(Collisions()=="0","A picture inside a table cell overlapped the cell text.");
            var cellDoc=ScribDoc.Serialize(Doc());window.Width=650;Pump(180);window.Width=1100;Pump(180);
            Require(Collisions()=="0" && ScribDoc.Serialize(Doc())==cellDoc,"Table picture fitting changed authored content or clipped text.");
            Pass("table-cell pictures keep their exclusion inside the cell while resizing the window");
            Js("window.cellPictureOffset=()=>{const b=document.querySelector('.picture-box').getBoundingClientRect(),c=document.querySelector('td').getBoundingClientRect();return b.top-c.top};window.cellPictureBefore=window.cellPictureOffset();window.tablePictureTop=document.querySelector('.picture-box').getBoundingClientRect().top;const e=scriblucent.editor(),p=e.schema.nodes.paragraph.create(null,e.schema.text('Text before the table.'));window.tablePrefix=p.nodeSize*4;e.view.dispatch(e.state.tr.insert(0,Array(4).fill(p)))"); Pump(200);
            Require(Js("Math.abs(window.cellPictureOffset()-window.cellPictureBefore)<1 && document.querySelector('.picture-box').getBoundingClientRect().top>window.tablePictureTop+20") == "true", "A floating picture did not follow its table cell when text was added above the table.");
            Js("(() => {const e=scriblucent.editor();e.view.dispatch(e.state.tr.delete(0,window.tablePrefix))})()"); Pump(150);
            Require(Js("Math.abs(window.cellPictureOffset()-window.cellPictureBefore)<1") == "true", "Removing text above the table detached its floating picture.");
            Pass("floating pictures stay attached to their table cell while surrounding text changes");
            Js("scriblucent.editor().commands.selectAll()");surface.Focus();Key("c","KeyC",67,2);
            Require(Clipboard.GetData(DataFormats.Html) is string copiedHtml && copiedHtml.Contains("src=\"data:image/png;base64,"),"Mixed text/picture clipboard HTML depended on an app-private image URL.");
            Pass("mixed text and pictures copy with embedded original bytes for other applications");
            var actionAttrs=(JsonObject)dragAttrs.DeepClone();
            actionAttrs["caption"]=new JsonObject { ["label"]="Figure",["text"]="Controls stay outside the picture and caption",["numbering"]=0,["position"]=0,["separator"]=": ",["excludeLabel"]=false };
            var actionDoc=ScribDoc.Doc([new JsonObject { ["type"]="paragraph",["content"]=new JsonArray(new JsonObject { ["type"]="image",["attrs"]=actionAttrs }) },
                new JsonObject { ["type"]="paragraph",["content"]=new JsonArray(new JsonObject { ["type"]="text",["text"]=string.Concat(Enumerable.Repeat("Editor text. ",1000)) }) }]);
            surface.Command("replaceDocument",new JsonObject { ["doc"]=actionDoc });Pump(200);
            Js("(()=>{let at;scriblucent.editor().state.doc.descendants((n,p)=>{if(n.type.name==='image')at=p});scriblucent.editor().commands.setNodeSelection(at);document.querySelector('#editor').scrollTop=0})()");Pump(200);
            string ExternalActions() => Js("(()=>{const a=document.querySelector('.picture-actions:not([hidden])');if(!a)return false;const b=a.getBoundingClientRect(),v=document.querySelector('#editor').getBoundingClientRect(),p=document.querySelector('.picture-box').getBoundingClientRect(),c=document.querySelector('.picture-caption').getBoundingClientRect();return b.left>=v.left&&b.top>=v.top&&b.right<=v.right&&b.bottom<=v.bottom&&[p,c].every(r=>b.right<=r.left||b.left>=r.right||b.bottom<=r.top||b.top>=r.bottom)})()");
            Require(ExternalActions()=="true","At the editor top, picture actions covered the picture/caption or left the viewport.");
            Js("document.querySelector('.picture-actions [data-action=lock]').click()");Pump(100);
            Require(ScribDoc.Flag(ScribDocImages.Nodes(Doc()).Single()["attrs"]?["lockAspect"])==false,"Portalled aspect-lock control did not work.");
            surface.Command("undo");Pump(100);
            var placementBaseline=ScribDoc.Serialize(Doc());
            surface.Post(new JsonObject { ["type"]="options",["options"]=new JsonObject { ["zoom"]=1.5 } });Pump(200);
            Require(ExternalActions()=="true" && Js("document.querySelector('.picture-actions button').getBoundingClientRect().width")=="32","Picture actions scaled with note zoom or covered the picture.");
            surface.Post(new JsonObject { ["type"]="options",["options"]=new JsonObject { ["zoom"]=1 } });Pump(200);
            Js("document.querySelector('#editor').scrollTop=60");Pump(160);Require(ExternalActions()=="true","Scrolling moved picture controls inside the photo.");
            Js("document.querySelector('#editor').scrollTop=0");Pump(160);
            Require(ScribDoc.Serialize(Doc())==placementBaseline,"Moving contextual controls changed note content.");
            Pass("shared action strip stays outside pictures/captions at the top edge, during scrolling and at 150% zoom; lock remains undoable");
            surface.Focus();Key("a","KeyA",65,2);Pump(100);
            Require(Js("[...document.querySelectorAll('.note-picture')].every(p=>p.classList.contains('picture-in-selection')&&getComputedStyle(p.querySelector('.picture-chrome')).opacity==='1'&&[...p.querySelectorAll('.picture-handle')].every(h=>getComputedStyle(h).visibility==='hidden'))")=="true","Ctrl+A did not visibly select pictures without showing resize handles.");
            Require(Js("!document.querySelector('.picture-actions')")=="true","Ctrl+A left single-picture action buttons visible.");
            foreach(var theme in new[]{"Dark","Light"}) {
                LoadNativeControlResources(theme);typeof(NoteEditorWindow).GetMethod("PostWebEditorOptions",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(editor,null);Pump(160);
                using var selectedPhoto=File.Create(Path.Combine(_output,"pictures-selection-"+theme.ToLowerInvariant()+".png"));
                Wait(core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,selectedPhoto));
            }
            Js("scriblucent.editor().commands.setTextSelection(2)");Pump(100);
            Require(Js("!document.querySelector('.picture-in-selection')")=="true" && ScribDoc.Serialize(Doc())==placementBaseline,"Collapsing the selection left a photo highlighted or changed note content.");
            Js("scriblucent.editor().commands.setNodeSelection(1)");Pump(100);
            Pass("real Ctrl+A highlights the picture and caption; collapsing clears it; direct selection restores picture controls");
            foreach (var theme in new[] { "Dark", "Light" })
            {
                LoadNativeControlResources(theme); typeof(NoteEditorWindow).GetMethod("PostWebEditorOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null);
                foreach (var motion in new[] { MotionPreference.Full, MotionPreference.Reduced, MotionPreference.Off }) {
                    MotionPolicy.Configure(motion, false);Pump(100);
                    var lightVisible=Js("getComputedStyle(document.querySelector('.picture-actions button'),'::after').display!=='none'")=="true";
                    Require(lightVisible==MotionPolicy.DecorativeMotion,"Picture command lighting did not respect the app's motion budget.");
                }
                File.WriteAllBytes(Path.Combine(_output, "pictures-" + theme.ToLowerInvariant() + ".png"), Convert.FromBase64String(
                    JsonNode.Parse(Wait(core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            }
            // Verify unlocked aspect ratio reveals all 4 DropLine edge rails, and tiny pictures stay compact without handle collisions.
            Js("document.querySelector('.picture-actions [data-action=lock]').click()"); Pump(200);
            Require(Js("['T','B','L','R'].every(h => getComputedStyle(document.querySelector('.handle-' + h)).display !== 'none')") == "true", "Unlocking aspect ratio did not reveal all four flanking edge rails.");
            File.WriteAllBytes(Path.Combine(_output, "pictures-unlocked-light.png"), Convert.FromBase64String(
                JsonNode.Parse(Wait(core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            surface.Command("undo"); Pump(120);
            Require(Js("['T','B','L','R'].every(h => getComputedStyle(document.querySelector('.handle-' + h)).display === 'none')") == "true", "Re-locking aspect ratio did not hide edge rails.");
            var tinyAttrs = (JsonObject)dragAttrs.DeepClone();
            tinyAttrs["width"] = 24; tinyAttrs["height"] = 18; tinyAttrs["lockAspect"] = false;
            var tinyDoc = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = "Before " },
                new JsonObject { ["type"] = "image", ["attrs"] = tinyAttrs },
                new JsonObject { ["type"] = "text", ["text"] = " after tiny inline picture." }) }]);
            surface.Command("replaceDocument", new JsonObject { ["doc"] = tinyDoc }); Pump(180);
            Js("(()=>{let at;scriblucent.editor().state.doc.descendants((n,p)=>{if(n.type.name==='image')at=p});scriblucent.editor().commands.setNodeSelection(at)})()"); Pump(180);
            Require(Js("(() => { const p = document.querySelector('.note-picture'); return p.dataset.tiny === '1' && ['T','B','L','R'].every(h => getComputedStyle(p.querySelector('.handle-' + h)).display === 'none'); })()") == "true", "Tiny picture did not enter compact mode or left colliding edge rails visible.");
            File.WriteAllBytes(Path.Combine(_output, "pictures-tiny-light.png"), Convert.FromBase64String(
                JsonNode.Parse(Wait(core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            surface.Command("replaceDocument", new JsonObject { ["doc"] = actionDoc.DeepClone() }); Pump(150);
            Require(window.SaveSession(session, false), "Final picture state did not save.");
            Pass("both themes, all motion modes, final save and private screenshots");
            var many = new JsonArray();
            for (var i=0;i<50;i++)
            {
                var id=Guid.NewGuid(); var media=NoteMediaStore.Put(WebEditorHost.MediaDirectory,id,bytes.ToArray());
                many.Add(new JsonObject { ["type"]="paragraph",["content"]=new JsonArray(new JsonObject { ["type"]="image",
                    ["attrs"]=ScribDocImages.Attributes(new NoteImageAttachment { Id=id,Width=240,Height=160,WrapMode=NoteImageWrapMode.Inline },media) },
                    new JsonObject { ["type"]="text",["text"]=" Text after picture "+i }) });
            }
            surface.Command("replaceDocument",new JsonObject { ["doc"]=new JsonObject { ["type"]="doc",["content"]=many } });Pump(700);
            var decoded = int.Parse(Js("[...document.images].filter(i=>i.naturalWidth>0).length"));
            Require(decoded>0&&decoded<40,$"Offscreen pictures were eagerly decoded: {decoded}/50.");
            Js("scriblucent.perf.start()");
            for(var i=0;i<15;i++) { Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent","{\"type\":\"mouseWheel\",\"x\":600,\"y\":300,\"deltaX\":0,\"deltaY\":120}"));Pump(35); }
            Pump(250);File.WriteAllText(Path.Combine(_output,"pictures-scroll-performance.json"),JsonNode.Parse(Js("JSON.stringify(scriblucent.perf.stop())"))!.GetValue<string>());
            Pass($"50-photo note: only {decoded} nearby pictures decoded initially; real wheel scrolling measured");
            VerifyOlderPictureNote(vm, service, dragAttrs, Pass);
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-pictures.txt"), checks);
            if (previousClipboard is not null) try { Clipboard.SetDataObject(previousClipboard,true); } catch { }
        }
    }

    private static void VerifyOlderPictureNote(MainViewModel vm, EditorWorkspaceService service, JsonObject sourceAttrs, Action<string> pass)
    {
        var window = service.Window!;
        var oldAttrs = (JsonObject)sourceAttrs.DeepClone(); oldAttrs["positioning"] = "canvas"; oldAttrs["wrap"] = "square"; oldAttrs["offsetX"] = 80; oldAttrs["offsetY"] = 200; oldAttrs["caption"] = null;
        var oldContent = ScribDoc.Serialize(ScribDoc.Doc([ScribDoc.Paragraph("A preceding paragraph"), new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = oldAttrs }, new JsonObject { ["type"] = "text", ["text"] = "Text beside an older floating picture" }) }]));
        Require(ScribDoc.TryParse(oldContent, out _), "The older web-note fixture is invalid.");
        var olderNote = vm.Notes.AddFromFile(new NoteDocument { Title = "Older floating coordinates", Content = oldContent, ContentFormat = ScribDoc.Format });
        service.OpenNote(olderNote); var olderSession = window.Sessions.Single(s => s.Key.Id == olderNote.Document.Id); var olderEditor = (NoteEditorWindow)olderSession.Editor;
        var opening = System.Diagnostics.Stopwatch.StartNew(); while (!olderEditor.WebEditorDocumentReady && opening.ElapsedMilliseconds < 15000) Pump(25);
        Require(olderEditor.WebEditorDocumentReady, "The older web note did not finish opening.");
        Require(!olderSession.Editor.WorkspaceDirty, "Coordinate normalization dirtied an older web note.");
        Require(Wait(olderEditor.WebEditor!.Core!.ExecuteScriptAsync("(() => {const b=document.querySelector('.picture-box').getBoundingClientRect(),r=document.querySelector('.note-surface').getBoundingClientRect(),s=getComputedStyle(document.querySelector('.note-surface'));return Math.abs(b.left-r.left-parseFloat(s.paddingLeft)-80)<1&&Math.abs(b.top-r.top-parseFloat(s.paddingTop)-200)<1})()")) == "true", "A canvas-format note changed its visible picture placement when reattached.");
        ((TextBox)olderEditor.FindName("TitleTextBox")).Text = "Older picture retitled";
        Require(window.SaveSession(olderSession, false) && olderNote.Document.Content == oldContent, "A title-only save rewrote old picture coordinates.");
        olderEditor.WebEditor!.Command("image", new JsonObject { ["action"] = "update", ["id"] = ScribDoc.Text(oldAttrs["mediaId"]), ["attrs"] = new JsonObject { ["width"] = 215 } }); Pump(150);
        Require(window.SaveSession(olderSession, false) && olderNote.Document.Content != oldContent && olderNote.Document.EditHistory.Any(h => h.Content == oldContent), "Editing an upgraded picture lost its original history.");
        Require(ScribDocImages.Nodes(ScribDoc.Parse(olderNote.Document.Content)).All(n => ScribDoc.Text(n["attrs"]?["positioning"]) is null), "Edited notes still contain canvas positioning.");
        pass("canvas-format notes retain placement and original bytes on open/title-only save, then preserve their original in history when edited");
    }

    private static void VerifyFollowingPictures(WebEditorSurface surface, JsonObject imageAttrs, Action<string> pass)
    {
        string Js(string script) => Wait(surface.Core!.ExecuteScriptAsync(script));
        foreach (var zoom in new[] { 1d, 1.5 })
        foreach (var wrap in new[] { "square", "topBottom", "inFront" })
        {
            var attrs = (JsonObject)imageAttrs.DeepClone(); attrs["wrap"] = wrap; attrs["positioning"] = null;
            attrs["offsetX"] = 80; attrs["offsetY"] = 200; attrs["width"] = 180; attrs["height"] = 120; attrs["caption"] = null;
            var doc = ScribDoc.Doc([ScribDoc.Paragraph("Text before the attached paragraph."),
                new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = attrs },
                    new JsonObject { ["type"] = "text", ["text"] = string.Concat(Enumerable.Repeat("Text stays readable around the picture. ", 15)) }) }, ScribDoc.Paragraph("Text afterwards.")]);
            surface.Post(new JsonObject { ["type"] = "options", ["options"] = new JsonObject { ["zoom"] = zoom, ["fullWidth"] = false } });
            surface.Command("replaceDocument", new JsonObject { ["doc"] = doc }); Pump(200);
            Js("window.pictureOffset=()=>{const b=document.querySelector('.picture-box').getBoundingClientRect(),r=document.querySelector('.note-surface').getBoundingClientRect();return b.top-r.top};window.initialPictureY=window.pictureOffset()");
            Js("(() => {const e=scriblucent.editor(),p=e.schema.nodes.paragraph.create(null,e.schema.text('Added text above.'));window.addedPicturePrefix=p.nodeSize*20;e.view.dispatch(e.state.tr.insert(0,Array(20).fill(p)));})()"); Pump(200);
            Require(Js("window.pictureOffset()>window.initialPictureY+100") == "true", "A floating picture did not follow its paragraph: " + wrap);
            Js("(() => {const e=scriblucent.editor();e.view.dispatch(e.state.tr.delete(0,window.addedPicturePrefix));})()"); Pump(200);
            Require(Js("Math.abs(window.pictureOffset()-window.initialPictureY)<1") == "true", "Deleting the added text did not restore the picture position: " + wrap);
            var saved = Wait(surface.FlushAsync()).Content;
            surface.Command("replaceDocument", new JsonObject { ["doc"] = ScribDoc.Parse(saved) }); Pump(150);
            Require(Js("Math.abs(window.pictureOffset()-window.initialPictureY)<1") == "true", "Reopening changed a paragraph-relative picture: " + wrap);
            Js("document.querySelector('#editor').scrollTop=80"); Pump(100);
            Require(Js("Math.abs(window.pictureOffset()-window.initialPictureY)<1") == "true", "Scrolling changed the picture's document placement.");
        }
        surface.Post(new JsonObject { ["type"] = "options", ["options"] = new JsonObject { ["zoom"] = 1 } }); Pump(100);
        pass("Square, Top/Bottom and In Front pictures follow their paragraphs through text insertion/deletion, scrolling, zoom and reopening");
    }
}
