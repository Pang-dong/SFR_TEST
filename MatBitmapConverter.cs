using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace SfrMtf
{
    /// <summary>
    /// OpenCvSharp Mat 与 WPF BitmapSource 互转工具类
    /// 不依赖 OpenCvSharp.WpfExtensions
    /// </summary>
    public static class MatBitmapConverter
    {
        /// <summary>
        /// 将 Mat 转换为 BitmapSource（用于 WPF 显示）
        /// </summary>
        /// <param name="mat">OpenCvSharp Mat 对象</param>
        /// <returns>WPF BitmapSource</returns>
        public static BitmapSource ToBitmapSource(Mat mat)
        {
            if (mat == null || mat.Empty())
            {
                return null;
            }

            // 确定像素格式
            PixelFormat pixelFormat;
            int channels = mat.Channels();

            switch (channels)
            {
                case 1:
                    pixelFormat = PixelFormats.Gray8;
                    break;
                case 3:
                    pixelFormat = PixelFormats.Bgr24;
                    break;
                case 4:
                    pixelFormat = PixelFormats.Bgra32;
                    break;
                default:
                    throw new NotSupportedException(
                        string.Format("不支持的通道数: {0}", channels));
            }

            // 确保 Mat 是连续的
            Mat continuous = mat.IsContinuous() ? mat : mat.Clone();

            try
            {
                int width = continuous.Width;
                int height = continuous.Height;
                int stride = (int)continuous.Step();

                // 创建 BitmapSource
                BitmapSource bitmapSource = BitmapSource.Create(
                    width,
                    height,
                    96,  // DPI X
                    96,  // DPI Y
                    pixelFormat,
                    null,  // 调色板
                    continuous.Data,
                    height * stride,
                    stride);

                // 冻结以允许跨线程访问
                bitmapSource.Freeze();

                return bitmapSource;
            }
            finally
            {
                // 如果创建了克隆，需要释放
                if (!mat.IsContinuous())
                {
                    continuous.Dispose();
                }
            }
        }

        /// <summary>
        /// 将 BitmapSource 转换为 Mat
        /// </summary>
        /// <param name="bitmapSource">WPF BitmapSource</param>
        /// <returns>OpenCvSharp Mat 对象</returns>
        public static Mat ToMat(BitmapSource bitmapSource)
        {
            if (bitmapSource == null)
            {
                return null;
            }

            // 确定 Mat 类型
            int channels;
            MatType matType;

            if (bitmapSource.Format == PixelFormats.Gray8)
            {
                channels = 1;
                matType = MatType.CV_8UC1;
            }
            else if (bitmapSource.Format == PixelFormats.Bgr24)
            {
                channels = 3;
                matType = MatType.CV_8UC3;
            }
            else if (bitmapSource.Format == PixelFormats.Bgra32)
            {
                channels = 4;
                matType = MatType.CV_8UC4;
            }
            else
            {
                // 转换为 Bgra32 格式
                FormatConvertedBitmap converted = new FormatConvertedBitmap();
                converted.BeginInit();
                converted.Source = bitmapSource;
                converted.DestinationFormat = PixelFormats.Bgra32;
                converted.EndInit();
                bitmapSource = converted;
                channels = 4;
                matType = MatType.CV_8UC4;
            }

            int width = bitmapSource.PixelWidth;
            int height = bitmapSource.PixelHeight;
            int stride = width * channels;

            // 创建 Mat
            Mat mat = new Mat(height, width, matType);

            // 复制像素数据
            bitmapSource.CopyPixels(
                new Int32Rect(0, 0, width, height),
                mat.Data,
                height * stride,
                stride);

            return mat;
        }

        /// <summary>
        /// 将 Mat 转换为 WriteableBitmap（可更新的位图）
        /// </summary>
        /// <param name="mat">OpenCvSharp Mat 对象</param>
        /// <returns>WPF WriteableBitmap</returns>
        public static WriteableBitmap ToWriteableBitmap(Mat mat)
        {
            if (mat == null || mat.Empty())
            {
                return null;
            }

            // 确定像素格式
            PixelFormat pixelFormat;
            int channels = mat.Channels();

            switch (channels)
            {
                case 1:
                    pixelFormat = PixelFormats.Gray8;
                    break;
                case 3:
                    pixelFormat = PixelFormats.Bgr24;
                    break;
                case 4:
                    pixelFormat = PixelFormats.Bgra32;
                    break;
                default:
                    throw new NotSupportedException(
                        string.Format("不支持的通道数: {0}", channels));
            }

            int width = mat.Width;
            int height = mat.Height;

            WriteableBitmap wb = new WriteableBitmap(width, height, 96, 96, pixelFormat, null);
            UpdateWriteableBitmap(wb, mat);

            return wb;
        }

        /// <summary>
        /// 更新已存在的 WriteableBitmap（避免重复创建）
        /// </summary>
        /// <param name="writeableBitmap">目标 WriteableBitmap</param>
        /// <param name="mat">源 Mat</param>
        public static void UpdateWriteableBitmap(WriteableBitmap writeableBitmap, Mat mat)
        {
            if (writeableBitmap == null || mat == null || mat.Empty())
            {
                return;
            }

            // 确保尺寸匹配
            if (writeableBitmap.PixelWidth != mat.Width ||
                writeableBitmap.PixelHeight != mat.Height)
            {
                throw new ArgumentException("WriteableBitmap 和 Mat 的尺寸不匹配");
            }

            // 确保 Mat 是连续的
            Mat continuous = mat.IsContinuous() ? mat : mat.Clone();

            try
            {
                writeableBitmap.Lock();

                int height = continuous.Height;
                int stride = (int)continuous.Step();

                // 复制像素数据
                CopyMemory(writeableBitmap.BackBuffer, continuous.Data, (uint)(height * stride));

                // 标记整个区域为脏区域
                writeableBitmap.AddDirtyRect(
                    new Int32Rect(0, 0, continuous.Width, continuous.Height));
            }
            finally
            {
                writeableBitmap.Unlock();

                if (!mat.IsContinuous())
                {
                    continuous.Dispose();
                }
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "CopyMemory", SetLastError = false)]
        private static extern void CopyMemory(IntPtr dest, IntPtr src, uint count);
    }
}
