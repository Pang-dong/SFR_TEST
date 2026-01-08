using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using OpenCvSharp;

namespace SfrMtf
{
    /// <summary>
    /// MainWindow.xaml 的交互逻辑
    /// </summary>
    public partial class MainWindow : System.Windows.Window
    {
        #region 字段

        private Mat _sourceImage;
        private Mat _roiImage;
        private SfrCalculator _calculator;

        // ROI 选择相关
        private bool _isSelecting;
        private System.Windows.Point _selectionStart;
        private System.Windows.Rect _selectedRect;

        #endregion

        #region 构造函数

        public MainWindow()
        {
            InitializeComponent();
            _calculator = new SfrCalculator();
        }

        #endregion

        #region 图像加载

        private void BtnLoadImage_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dialog = new OpenFileDialog();
            dialog.Filter = "图像文件|*.bmp;*.jpg;*.jpeg;*.png;*.tiff;*.tif|所有文件|*.*";
            dialog.Title = "选择倾斜边缘测试图像";

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    // 释放之前的图像
                    if (_sourceImage != null)
                    {
                        _sourceImage.Dispose();
                    }

                    // 加载新图像
                    _sourceImage = new Mat(dialog.FileName, ImreadModes.Color);

                    if (_sourceImage.Empty())
                    {
                        MessageBox.Show("无法加载图像文件", "错误",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    // 显示图像
                    DisplayImage(_sourceImage, ImageDisplay);

                    // 清除之前的 ROI
                    ClearRoi();

                    TxtStatus.Text = "图像已加载，请用鼠标拖拽选择包含倾斜边缘的 ROI 区域";
                }
                catch (Exception ex)
                {
                    MessageBox.Show("加载图像失败: " + ex.Message, "错误",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void DisplayImage(Mat image, Image imageControl)
        {
            if (image == null || image.Empty())
            {
                return;
            }

            try
            {
                // 使用自定义转换器
                BitmapSource bitmapSource = MatBitmapConverter.ToBitmapSource(image);
                imageControl.Source = bitmapSource;
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "显示图像失败: " + ex.Message;
            }
        }

        #endregion

        #region ROI 选择

        private void SelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_sourceImage == null || _sourceImage.Empty())
            {
                return;
            }

            _isSelecting = true;
            _selectionStart = e.GetPosition(SelectionCanvas);

            Canvas.SetLeft(SelectionRect, _selectionStart.X);
            Canvas.SetTop(SelectionRect, _selectionStart.Y);
            SelectionRect.Width = 0;
            SelectionRect.Height = 0;
            SelectionRect.Visibility = Visibility.Visible;

            SelectionCanvas.CaptureMouse();
        }

        private void SelectionCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isSelecting)
            {
                return;
            }

            System.Windows.Point currentPoint = e.GetPosition(SelectionCanvas);

            double x = Math.Min(currentPoint.X, _selectionStart.X);
            double y = Math.Min(currentPoint.Y, _selectionStart.Y);
            double width = Math.Abs(currentPoint.X - _selectionStart.X);
            double height = Math.Abs(currentPoint.Y - _selectionStart.Y);

            Canvas.SetLeft(SelectionRect, x);
            Canvas.SetTop(SelectionRect, y);
            SelectionRect.Width = width;
            SelectionRect.Height = height;
        }

        private void SelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isSelecting)
            {
                return;
            }

            _isSelecting = false;
            SelectionCanvas.ReleaseMouseCapture();

            // 获取选择框在控件坐标系中的位置
            double rectX = Canvas.GetLeft(SelectionRect);
            double rectY = Canvas.GetTop(SelectionRect);
            double rectWidth = SelectionRect.Width;
            double rectHeight = SelectionRect.Height;

            if (rectWidth < 10 || rectHeight < 10)
            {
                TxtStatus.Text = "选择区域太小，请重新选择";
                SelectionRect.Visibility = Visibility.Collapsed;
                return;
            }

            _selectedRect = new System.Windows.Rect(rectX, rectY, rectWidth, rectHeight);

            // 转换为图像坐标
            OpenCvSharp.Rect imageRect = ConvertToImageCoordinates(_selectedRect);

            // 验证坐标范围
            if (imageRect.X < 0) imageRect.X = 0;
            if (imageRect.Y < 0) imageRect.Y = 0;
            if (imageRect.X + imageRect.Width > _sourceImage.Width)
            {
                imageRect.Width = _sourceImage.Width - imageRect.X;
            }
            if (imageRect.Y + imageRect.Height > _sourceImage.Height)
            {
                imageRect.Height = _sourceImage.Height - imageRect.Y;
            }

            if (imageRect.Width < 10 || imageRect.Height < 10)
            {
                TxtStatus.Text = "选择区域太小，请重新选择";
                return;
            }

            // 提取 ROI
            try
            {
                if (_roiImage != null)
                {
                    _roiImage.Dispose();
                }

                _roiImage = new Mat(_sourceImage, imageRect).Clone();

                // 显示 ROI 预览
                DisplayImage(_roiImage, RoiPreview);

                BtnCalculate.IsEnabled = true;
                TxtStatus.Text = string.Format("已选择 ROI: {0}x{1} 像素，点击\"计算 SFR/MTF\"进行分析",
                    imageRect.Width, imageRect.Height);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "提取 ROI 失败: " + ex.Message;
            }
        }

        private OpenCvSharp.Rect ConvertToImageCoordinates(System.Windows.Rect controlRect)
        {
            // 获取图像在控件中的实际显示尺寸和位置
            double controlWidth = SelectionCanvas.ActualWidth;
            double controlHeight = SelectionCanvas.ActualHeight;

            int imageWidth = _sourceImage.Width;
            int imageHeight = _sourceImage.Height;

            // 计算缩放比例 (Uniform 模式)
            double scaleX = imageWidth / controlWidth;
            double scaleY = imageHeight / controlHeight;
            double scale = Math.Max(scaleX, scaleY);

            // 计算图像在控件中的偏移
            double renderedWidth = imageWidth / scale;
            double renderedHeight = imageHeight / scale;
            double offsetX = (controlWidth - renderedWidth) / 2;
            double offsetY = (controlHeight - renderedHeight) / 2;

            // 转换坐标
            int x = (int)((controlRect.X - offsetX) * scale);
            int y = (int)((controlRect.Y - offsetY) * scale);
            int width = (int)(controlRect.Width * scale);
            int height = (int)(controlRect.Height * scale);

            return new OpenCvSharp.Rect(x, y, width, height);
        }

        private void BtnClearRoi_Click(object sender, RoutedEventArgs e)
        {
            ClearRoi();
        }

        private void ClearRoi()
        {
            if (_roiImage != null)
            {
                _roiImage.Dispose();
                _roiImage = null;
            }

            SelectionRect.Visibility = Visibility.Collapsed;
            RoiPreview.Source = null;
            BtnCalculate.IsEnabled = false;
            BtnExportCsv.IsEnabled = false;

            ClearMtfChart();
            TxtMtf50.Text = "--";
            TxtEdgeAngle.Text = "--";

            if (_sourceImage != null && !_sourceImage.Empty())
            {
                TxtStatus.Text = "ROI 已清除，请重新选择";
            }
            else
            {
                TxtStatus.Text = "请加载图像并选择 ROI";
            }
        }

        #endregion

        #region SFR/MTF 计算

        private void BtnCalculate_Click(object sender, RoutedEventArgs e)
        {
            if (_roiImage == null || _roiImage.Empty())
            {
                TxtStatus.Text = "请先选择 ROI 区域";
                return;
            }

            TxtStatus.Text = "正在计算...";
            BtnCalculate.IsEnabled = false;

            try
            {
                // 执行计算 (gamma = 1.0 表示不进行 gamma 校正)
                bool success = _calculator.Calculate(_roiImage, 1.0);

                if (success)
                {
                    // 显示结果
                    TxtMtf50.Text = string.Format("{0:F4} cycles/pixel", _calculator.MTF50);
                    TxtEdgeAngle.Text = string.Format("{0:F2}°", _calculator.EdgeAngle);
                    TxtStatus.Text = "计算完成";

                    // 绘制 MTF 曲线
                    DrawMtfChart();

                    BtnExportCsv.IsEnabled = true;
                }
                else
                {
                    TxtStatus.Text = "计算失败，请检查 ROI 是否包含有效的倾斜边缘";
                    TxtMtf50.Text = "--";
                    TxtEdgeAngle.Text = "--";
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "计算出错: " + ex.Message;
            }
            finally
            {
                BtnCalculate.IsEnabled = true;
            }
        }

        #endregion

        #region MTF 图表绘制

        private void MtfCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_calculator.MTF != null && _calculator.MTF.Length > 0)
            {
                DrawMtfChart();
            }
        }

        private void DrawMtfChart()
        {
            MtfCanvas.Children.Clear();

            if (_calculator.MTF == null || _calculator.Frequencies == null)
            {
                return;
            }

            double canvasWidth = MtfCanvas.ActualWidth;
            double canvasHeight = MtfCanvas.ActualHeight;

            if (canvasWidth < 10 || canvasHeight < 10)
            {
                return;
            }

            // 边距
            double marginLeft = 50;
            double marginRight = 20;
            double marginTop = 20;
            double marginBottom = 40;

            double chartWidth = canvasWidth - marginLeft - marginRight;
            double chartHeight = canvasHeight - marginTop - marginBottom;

            // 绘制背景
            Rectangle background = new Rectangle();
            background.Width = chartWidth;
            background.Height = chartHeight;
            background.Fill = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
            background.Stroke = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55));
            background.StrokeThickness = 1;
            Canvas.SetLeft(background, marginLeft);
            Canvas.SetTop(background, marginTop);
            MtfCanvas.Children.Add(background);

            // 绘制网格线
            DrawGridLines(marginLeft, marginTop, chartWidth, chartHeight);

            // 绘制 MTF50 参考线
            DrawMtf50Line(marginLeft, marginTop, chartWidth, chartHeight);

            // 绘制 MTF 曲线
            DrawMtfCurve(marginLeft, marginTop, chartWidth, chartHeight);

            // 绘制坐标轴标签
            DrawAxisLabels(marginLeft, marginTop, chartWidth, chartHeight, marginBottom);
        }

        private void DrawGridLines(double marginLeft, double marginTop,
            double chartWidth, double chartHeight)
        {
            SolidColorBrush gridBrush = new SolidColorBrush(Color.FromRgb(0x40, 0x40, 0x40));

            // 水平网格线 (0.2, 0.4, 0.6, 0.8)
            for (int i = 1; i < 5; i++)
            {
                double y = marginTop + chartHeight * (1 - i * 0.2);
                Line line = new Line();
                line.X1 = marginLeft;
                line.Y1 = y;
                line.X2 = marginLeft + chartWidth;
                line.Y2 = y;
                line.Stroke = gridBrush;
                line.StrokeThickness = 1;
                line.StrokeDashArray = new DoubleCollection(new double[] { 4, 4 });
                MtfCanvas.Children.Add(line);
            }

            // 垂直网格线 (0.2, 0.4, 0.6, 0.8)
            for (int i = 1; i < 5; i++)
            {
                double x = marginLeft + chartWidth * i * 0.2;
                Line line = new Line();
                line.X1 = x;
                line.Y1 = marginTop;
                line.X2 = x;
                line.Y2 = marginTop + chartHeight;
                line.Stroke = gridBrush;
                line.StrokeThickness = 1;
                line.StrokeDashArray = new DoubleCollection(new double[] { 4, 4 });
                MtfCanvas.Children.Add(line);
            }
        }

        private void DrawMtf50Line(double marginLeft, double marginTop,
            double chartWidth, double chartHeight)
        {
            double y = marginTop + chartHeight * 0.5;
            Line line = new Line();
            line.X1 = marginLeft;
            line.Y1 = y;
            line.X2 = marginLeft + chartWidth;
            line.Y2 = y;
            line.Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xAA, 0x00));
            line.StrokeThickness = 1;
            line.StrokeDashArray = new DoubleCollection(new double[] { 6, 3 });
            MtfCanvas.Children.Add(line);

            // MTF50 标签
            TextBlock label = new TextBlock();
            label.Text = "MTF50";
            label.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xAA, 0x00));
            label.FontSize = 10;
            Canvas.SetLeft(label, marginLeft + 5);
            Canvas.SetTop(label, y - 15);
            MtfCanvas.Children.Add(label);
        }

        private void DrawMtfCurve(double marginLeft, double marginTop,
            double chartWidth, double chartHeight)
        {
            double[] mtf = _calculator.MTF;
            double[] freq = _calculator.Frequencies;

            if (mtf == null || freq == null)
            {
                return;
            }

            int dataLength = Math.Min(mtf.Length, freq.Length);

            // 只绘制到 Nyquist 频率 (freq <= 1.0)
            int endIndex = dataLength;
            for (int i = 0; i < dataLength; i++)
            {
                if (freq[i] > 1.0)
                {
                    endIndex = i;
                    break;
                }
            }

            if (endIndex < 2)
            {
                return;
            }

            Polyline polyline = new Polyline();
            polyline.Stroke = new SolidColorBrush(Color.FromRgb(0x00, 0xFF, 0x00));
            polyline.StrokeThickness = 2;

            PointCollection points = new PointCollection();

            for (int i = 0; i < endIndex; i++)
            {
                double x = marginLeft + (freq[i] / 1.0) * chartWidth;
                double y = marginTop + (1 - mtf[i]) * chartHeight;

                // 限制 Y 值在图表范围内
                if (y < marginTop) y = marginTop;
                if (y > marginTop + chartHeight) y = marginTop + chartHeight;

                points.Add(new System.Windows.Point(x, y));
            }

            polyline.Points = points;
            MtfCanvas.Children.Add(polyline);

            // 标记 MTF50 点
            if (_calculator.MTF50 > 0 && _calculator.MTF50 <= 1.0)
            {
                double mtf50X = marginLeft + (_calculator.MTF50 / 1.0) * chartWidth;
                double mtf50Y = marginTop + 0.5 * chartHeight;

                Ellipse marker = new Ellipse();
                marker.Width = 8;
                marker.Height = 8;
                marker.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x00, 0x00));
                marker.Stroke = new SolidColorBrush(Colors.White);
                marker.StrokeThickness = 1;
                Canvas.SetLeft(marker, mtf50X - 4);
                Canvas.SetTop(marker, mtf50Y - 4);
                MtfCanvas.Children.Add(marker);
            }
        }

        private void DrawAxisLabels(double marginLeft, double marginTop,
            double chartWidth, double chartHeight, double marginBottom)
        {
            SolidColorBrush textBrush = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA));

            // Y 轴标签 (MTF 值)
            for (int i = 0; i <= 5; i++)
            {
                double value = i * 0.2;
                double y = marginTop + chartHeight * (1 - value);

                TextBlock label = new TextBlock();
                label.Text = value.ToString("F1");
                label.Foreground = textBrush;
                label.FontSize = 10;
                Canvas.SetLeft(label, marginLeft - 25);
                Canvas.SetTop(label, y - 7);
                MtfCanvas.Children.Add(label);
            }

            // X 轴标签 (频率)
            for (int i = 0; i <= 5; i++)
            {
                double value = i * 0.2;
                double x = marginLeft + chartWidth * value;

                TextBlock label = new TextBlock();
                label.Text = value.ToString("F1");
                label.Foreground = textBrush;
                label.FontSize = 10;
                Canvas.SetLeft(label, x - 10);
                Canvas.SetTop(label, marginTop + chartHeight + 5);
                MtfCanvas.Children.Add(label);
            }

            // 轴标题
            TextBlock xTitle = new TextBlock();
            xTitle.Text = "空间频率 (cycles/pixel)";
            xTitle.Foreground = textBrush;
            xTitle.FontSize = 11;
            Canvas.SetLeft(xTitle, marginLeft + chartWidth / 2 - 60);
            Canvas.SetTop(xTitle, marginTop + chartHeight + 22);
            MtfCanvas.Children.Add(xTitle);
        }

        private void ClearMtfChart()
        {
            MtfCanvas.Children.Clear();
        }

        #endregion

        #region 导出

        private void BtnExportCsv_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog dialog = new SaveFileDialog();
            dialog.Filter = "CSV 文件|*.csv";
            dialog.FileName = "mtf_result";
            dialog.Title = "导出 MTF 数据";

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    _calculator.ExportToCsv(dialog.FileName);
                    TxtStatus.Text = "已导出到: " + dialog.FileName;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("导出失败: " + ex.Message, "错误",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        #endregion

        #region 窗口关闭

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

            // 释放资源
            if (_sourceImage != null)
            {
                _sourceImage.Dispose();
            }
            if (_roiImage != null)
            {
                _roiImage.Dispose();
            }
        }

        #endregion
    }
}