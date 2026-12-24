using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
namespace Revision.App.Controls;

/// <summary>Photos of handwritten work: choose, drop, paste, rotate and crop. Images are re-encoded, which removes camera metadata.</summary>
public sealed class PhotoBox : UserControl
{
    readonly Func<byte[], string> _add; readonly Func<string, byte[]?> _get; readonly WrapPanel _list = new(); public List<string> Ids { get; } = []; public event Action? Edited; const int Max = 6;
    public PhotoBox(IEnumerable<string>? ids, Func<byte[], string> add, Func<string, byte[]?> get)
    { _add = add; _get = get; if (ids != null) Ids.AddRange(ids); AllowDrop = true; Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) foreach (var x in f) File(x); }; var hint = Ui.Text("or drop or paste a photo of your working", 13, "Muted"); hint.VerticalAlignment = VerticalAlignment.Center; Content = Ui.Col(8, Ui.Row(10, Ui.Button("Add photo", Pick), Ui.Button("Paste", Paste), hint), _list); Show(); }
    void Pick() { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Photos|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.webp", Multiselect = true }; if (d.ShowDialog() == true) foreach (var f in d.FileNames) File(f); }
    void Paste() { try { if (Clipboard.GetImage() is { } b) Put(b); else if (Clipboard.ContainsFileDropList()) foreach (var f in Clipboard.GetFileDropList()) File(f!); else MessageBox.Show("Copy a photo first, then choose Paste.", "Paste photo"); } catch (System.Runtime.InteropServices.COMException) { } }
    void File(string f) { try { if (new FileInfo(f).Length > 30_000_000) { MessageBox.Show("That photo is over 30 MB. Choose a smaller one.", "Add photo"); return; } var b = BitmapFrame.Create(new MemoryStream(System.IO.File.ReadAllBytes(f)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); BitmapSource s = b; int o = 1; try { if ((b.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort u) o = u; } catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { } if (o is 3 or 6 or 8) s = new TransformedBitmap(b, new RotateTransform(o == 6 ? 90 : o == 3 ? 180 : 270)); Put(s); } catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException) { MessageBox.Show("That file couldn't be opened as a photo.", "Add photo"); } }
    public void Put(BitmapSource b) { if (Ids.Count >= Max) { MessageBox.Show($"You can add up to {Max} photos to one answer.", "Add photo"); return; } Ids.Add(_add(Encode(b))); Show(); Edited?.Invoke(); }
    /// <summary>Scales large photos down and writes a clean JPEG with no metadata.</summary>
    public static byte[] Encode(BitmapSource b) { double k = Math.Min(1, 2000.0 / Math.Max(b.PixelWidth, b.PixelHeight)); if (k < 1) b = new TransformedBitmap(b, new ScaleTransform(k, k)); var plain = new FormatConvertedBitmap(b, PixelFormats.Bgr24, null, 0); var e = new JpegBitmapEncoder { QualityLevel = 88 }; e.Frames.Add(BitmapFrame.Create(plain, null, null, null)); using var m = new MemoryStream(); e.Save(m); return m.ToArray(); }
    void Swap(int i, BitmapSource b) { Ids[i] = _add(Encode(b)); Show(); Edited?.Invoke(); }
    void Show()
    {
        _list.Children.Clear();
        for (int n = 0; n < Ids.Count; n++) { int i = n; var b = BlockView.Bitmap(_get(Ids[i])); if (b == null) continue; var img = new Button { Content = new Image { Source = b, MaxWidth = 170, MaxHeight = 130 }, Cursor = Cursors.Hand }.Named($"Open photo {i + 1}"); img.SetResourceReference(StyleProperty, "Bare"); img.Click += (_, _) => new ZoomWindow(b, "Your photo") { Owner = Window.GetWindow(this) }.ShowDialog(); var c = Ui.Card(Ui.Col(6, img, Ui.Row(4, Ui.Button("Rotate", () => Swap(i, new TransformedBitmap(b, new RotateTransform(90)))), Ui.Button("Crop", () => { var w = new CropWindow(b) { Owner = Window.GetWindow(this) }; if (w.ShowDialog() == true) Swap(i, w.Result!); }), Ui.Button("Remove", () => { Ids.RemoveAt(i); Show(); Edited?.Invoke(); }))), pad: 8); c.Margin = new Thickness(0, 0, 8, 8); _list.Children.Add(c); }
    }
}
sealed class CropWindow : Window
{
    public BitmapSource? Result; 
    public CropWindow(BitmapSource b)
    {
        Title = "Crop photo"; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; this.Res(BackgroundProperty, "Page"); double k = Math.Min(800.0 / b.PixelWidth, 560.0 / b.PixelHeight); var cv = new Canvas { Width = b.PixelWidth * k, Height = b.PixelHeight * k, Background = new ImageBrush(b), Cursor = Cursors.Cross }; var r = new Rectangle { StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(40, 0, 120, 100)) }.Res(Shape.StrokeProperty, "Accent"); cv.Children.Add(r); Point s = default; Rect sel = default;
        cv.MouseLeftButtonDown += (_, e) => { s = e.GetPosition(cv); cv.CaptureMouse(); }; cv.MouseLeftButtonUp += (_, _) => cv.ReleaseMouseCapture(); cv.MouseMove += (_, e) => { if (!cv.IsMouseCaptured) return; var p = e.GetPosition(cv); sel = Rect.Intersect(new Rect(s, p), new Rect(0, 0, cv.Width, cv.Height)); if (sel.IsEmpty) return; Canvas.SetLeft(r, sel.X); Canvas.SetTop(r, sel.Y); r.Width = sel.Width; r.Height = sel.Height; };
        var ok = Ui.Button("Crop", () => { if (sel.IsEmpty || sel.Width < 10 || sel.Height < 10) return; var i = new Int32Rect((int)(sel.X / k), (int)(sel.Y / k), Math.Max(1, (int)(sel.Width / k)), Math.Max(1, (int)(sel.Height / k))); i.Width = Math.Min(i.Width, b.PixelWidth - i.X); i.Height = Math.Min(i.Height, b.PixelHeight - i.Y); Result = new CroppedBitmap(b, i); DialogResult = true; }, "Primary"); var bar = Ui.Row(8, ok, Ui.Button("Cancel", Close)); bar.HorizontalAlignment = HorizontalAlignment.Right; var col = Ui.Col(10, Ui.Text("Drag a box around the part to keep."), cv, bar); col.Margin = new Thickness(16); Content = col;
    }
}
