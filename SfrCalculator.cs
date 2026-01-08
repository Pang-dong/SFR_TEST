using System;
using OpenCvSharp;

namespace SfrMtf
{
    /// <summary>
    /// SFR/MTF 计算器 - 基于 ISO 12233 倾斜边缘法
    /// 用于测量摄像头解析力/清晰度
    /// C# 7.0 兼容版本
    /// </summary>
    public class SfrCalculator
    {
        #region 属性

        /// <summary>
        /// 边缘扩展函数 (Edge Spread Function)
        /// </summary>
        public double[] ESF { get; private set; }

        /// <summary>
        /// 线扩展函数 (Line Spread Function)
        /// </summary>
        public double[] LSF { get; private set; }

        /// <summary>
        /// 调制传递函数 (Modulation Transfer Function)
        /// </summary>
        public double[] MTF { get; private set; }

        /// <summary>
        /// 空间频率数组 (cycles/pixel)
        /// </summary>
        public double[] Frequencies { get; private set; }

        /// <summary>
        /// 检测到的边缘角度 (度)
        /// </summary>
        public double EdgeAngle { get; private set; }

        /// <summary>
        /// MTF50 值 - MTF 降至 0.5 时的空间频率
        /// </summary>
        public double MTF50 { get; private set; }

        /// <summary>
        /// 边缘斜率
        /// </summary>
        public double EdgeSlope { get; private set; }

        /// <summary>
        /// 边缘截距
        /// </summary>
        public double EdgeIntercept { get; private set; }

        #endregion

        #region 常量

        private const double PI = 3.14159265358979323846;
        private const int OVERSAMPLE_FACTOR = 4;

        #endregion

        #region 主计算方法

        /// <summary>
        /// 执行 SFR/MTF 计算
        /// </summary>
        /// <param name="roiImage">ROI 图像 (灰度或彩色)</param>
        /// <param name="gamma">Gamma 值，用于反 gamma 校正，1.0 表示不校正</param>
        /// <returns>计算是否成功</returns>
        public bool Calculate(Mat roiImage, double gamma = 1.0)
        {
            if (roiImage == null || roiImage.Empty())
            {
                return false;
            }

            try
            {
                // 1. 转换为灰度图
                Mat gray = new Mat();
                if (roiImage.Channels() > 1)
                {
                    Cv2.CvtColor(roiImage, gray, ColorConversionCodes.BGR2GRAY);
                }
                else
                {
                    roiImage.CopyTo(gray);
                }

                // 2. Gamma 反校正（线性化）
                Mat linearized = DeGamma(gray, gamma);
                gray.Dispose();

                // 3. 检测边缘位置（质心法）
                double ccOffset;
                double[] yShifts;
                double[] cenShifts = FindCentroids(linearized, out yShifts, out ccOffset);

                if (cenShifts == null || cenShifts.Length == 0)
                {
                    linearized.Dispose();
                    return false;
                }

                // 4. 简单线性回归拟合边缘
                double slope, intercept;
                SimpleLinearRegression(cenShifts, yShifts, out slope, out intercept);
                EdgeSlope = slope;
                EdgeIntercept = intercept;
                EdgeAngle = Math.Atan(1.0 / slope) * 180.0 / PI;

                // 5. 调整行数为完整斜率周期
                int height = linearized.Rows;
                int width = linearized.Cols;
                ReduceRows(slope, ref height);

                // 6. 更新质心偏移
                ccOffset = ccOffset + 0.5 + intercept - width / 2.0;

                // 7. 4倍过采样构建 ESF
                int samplingLen = width * OVERSAMPLE_FACTOR;
                ESF = OverSampling(linearized, slope, ccOffset, height, width, ref samplingLen);

                if (ESF == null || ESF.Length == 0)
                {
                    linearized.Dispose();
                    return false;
                }

                // 8. 应用 Hamming 窗并计算 LSF
                LSF = ApplyHammingWindow(ESF, samplingLen);

                // 9. DFT 计算 MTF
                MTF = ComputeDFT(LSF, samplingLen);

                // 10. 生成频率轴
                int mtfWidth = samplingLen / 4;
                Frequencies = new double[mtfWidth + 1];
                for (int i = 0; i <= mtfWidth; i++)
                {
                    Frequencies[i] = (double)i / mtfWidth;
                }

                // 11. 计算 MTF50
                MTF50 = FindMTF50();

                linearized.Dispose();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region Gamma 校正

        /// <summary>
        /// Gamma 反校正 - 将 gamma 编码的图像转换为线性光
        /// </summary>
        private Mat DeGamma(Mat src, double gamma)
        {
            if (Math.Abs(gamma - 1.0) < 0.001)
            {
                return src.Clone();
            }

            Mat result = new Mat(src.Size(), MatType.CV_8UC1);
            double invGamma = 1.0 / gamma;

            // 构建查找表以提高性能
            byte[] lut = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                double normalized = i / 255.0;
                double corrected = Math.Pow(normalized, invGamma);
                lut[i] = (byte)(corrected * 255.0 + 0.5);
            }

            // 使用 Mat.FromArray 创建查找表，这是更安全的方式
            using (Mat lutMat = CreateLutMat(lut))
            {
                Cv2.LUT(src, lutMat, result);
            }

            return result;
        }

        /// <summary>
        /// 安全地创建 LUT Mat
        /// </summary>
        private Mat CreateLutMat(byte[] lut)
        {
            Mat lutMat = new Mat(1, 256, MatType.CV_8UC1);
            for (int i = 0; i < 256; i++)
            {
                lutMat.Set<byte>(0, i, lut[i]);
            }
            return lutMat;
        }

        #endregion

        #region 质心检测

        /// <summary>
        /// 使用质心法检测每行的边缘位置
        /// </summary>
        private double[] FindCentroids(Mat src, out double[] yShifts, out double ccOffset)
        {
            int height = src.Rows;
            int width = src.Cols;

            // 使用双边滤波平滑图像
            Mat tempSrc = new Mat();
            Cv2.BilateralFilter(src, tempSrc, 3, 200, 200);

            double[] cenShifts = new double[height];
            yShifts = new double[height];

            // 计算每行的质心
            for (int i = 0; i < height; i++)
            {
                double molecule = 0;
                double denominator = 0;

                for (int j = 0; j < width - 1; j++)
                {
                    double current = tempSrc.At<byte>(i, j);
                    double next = tempSrc.At<byte>(i, j + 1);
                    double diff = next - current;
                    molecule += diff * j;
                    denominator += diff;
                }

                if (Math.Abs(denominator) > 0.001)
                {
                    cenShifts[i] = molecule / denominator;
                }
                else
                {
                    cenShifts[i] = width / 2.0;
                }
            }

            // 检查边缘是否太靠近图像边界
            if (cenShifts[0] < 2.0 || width - cenShifts[0] < 2.0)
            {
                tempSrc.Dispose();
                ccOffset = 0;
                return null;
            }

            if (cenShifts[height - 1] < 2.0 || width - cenShifts[height - 1] < 2.0)
            {
                tempSrc.Dispose();
                ccOffset = 0;
                return null;
            }

            // 计算相对于图像中心的偏移
            int halfYSize = height / 2;
            ccOffset = cenShifts[halfYSize];

            for (int i = 0; i < height; i++)
            {
                cenShifts[i] -= ccOffset;
                yShifts[i] = i - halfYSize;
            }

            // 高斯模糊处理，但保留边缘附近的原始值
            Mat blurSrc = new Mat();
            Cv2.GaussianBlur(src, blurSrc, new Size(3, 3), 0);

            for (int i = 0; i < height; i++)
            {
                int centerX = (int)(cenShifts[i] + ccOffset);
                int startX = Math.Max(0, centerX - 10);
                int endX = Math.Min(width, centerX + 10);

                for (int j = startX; j < endX; j++)
                {
                    blurSrc.Set<byte>(i, j, src.At<byte>(i, j));
                }
            }

            tempSrc.Dispose();
            blurSrc.Dispose();

            return cenShifts;
        }

        #endregion

        #region 线性回归

        /// <summary>
        /// 简单线性回归
        /// </summary>
        private void SimpleLinearRegression(double[] cenShifts, double[] yShifts,
            out double slope, out double intercept)
        {
            int n = yShifts.Length;
            double xAvg = 0, yAvg = 0;

            for (int i = 0; i < n; i++)
            {
                xAvg += cenShifts[i];
                yAvg += yShifts[i];
            }
            xAvg /= n;
            yAvg /= n;

            double numerator = 0;
            double denominator = 0;

            for (int i = 0; i < n; i++)
            {
                double xDiff = cenShifts[i] - xAvg;
                numerator += xDiff * (yShifts[i] - yAvg);
                denominator += xDiff * xDiff;
            }

            slope = denominator != 0 ? numerator / denominator : 0;
            intercept = yAvg - slope * xAvg;
        }

        /// <summary>
        /// 调整行数为完整斜率周期
        /// </summary>
        private void ReduceRows(double slope, ref int height)
        {
            double absSlope = Math.Abs(slope);
            if (absSlope > 0.001)
            {
                int cycles = (int)(height / absSlope);
                int newHeight = (int)(absSlope * cycles);
                if (newHeight < height)
                {
                    height = newHeight;
                }
            }
        }

        #endregion

        #region 过采样

        /// <summary>
        /// 4倍过采样构建边缘扩展函数 (ESF)
        /// </summary>
        private double[] OverSampling(Mat src, double slope, double ccOffset,
            int height, int width, ref int samplingLen)
        {
            double[] rowShifts = new double[height];
            int halfY = height / 2;

            // 计算每行的像素偏移以对齐质心
            for (int i = 0; i < height; i++)
            {
                rowShifts[i] = (double)(i - halfY) / slope + ccOffset;
            }

            // 创建数据映射
            int totalPixels = height * width;
            double[] dataMap = new double[totalPixels];
            double[] data = new double[totalPixels];

            for (int i = 0; i < height; i++)
            {
                int baseIndex = width * i;
                for (int j = 0; j < width; j++)
                {
                    dataMap[baseIndex + j] = j - rowShifts[i];
                    data[baseIndex + j] = src.At<byte>(i, j);
                }
            }

            // 初始化采样条
            double[] samplingBar = new double[samplingLen];
            int[] mappingCount = new int[samplingLen];

            // 将原始数据映射到 4 倍采样数据
            for (int i = 0; i < totalPixels; i++)
            {
                int mappingIndex = (int)(OVERSAMPLE_FACTOR * dataMap[i]);
                if (mappingIndex >= 0 && mappingIndex < samplingLen)
                {
                    samplingBar[mappingIndex] += data[i];
                    mappingCount[mappingIndex]++;
                }
            }

            // 平均采样值并插值缺失值
            for (int i = 0; i < samplingLen; i++)
            {
                if (mappingCount[i] == 0)
                {
                    // 向左或向右查找最近的有效值
                    bool found = false;
                    int k = 1;

                    if (i == 0)
                    {
                        while (!found && (i + k) < samplingLen)
                        {
                            if (mappingCount[i + k] != 0)
                            {
                                samplingBar[i] = samplingBar[i + k] / mappingCount[i + k];
                                found = true;
                            }
                            else
                            {
                                k++;
                            }
                        }
                    }
                    else
                    {
                        while (!found && (i - k) >= 0)
                        {
                            if (mappingCount[i - k] != 0)
                            {
                                samplingBar[i] = samplingBar[i - k];
                                found = true;
                            }
                            else
                            {
                                k++;
                            }
                        }

                        if (!found)
                        {
                            k = 1;
                            while (!found && (i + k) < samplingLen)
                            {
                                if (mappingCount[i + k] != 0)
                                {
                                    samplingBar[i] = samplingBar[i + k] / mappingCount[i + k];
                                    found = true;
                                }
                                else
                                {
                                    k++;
                                }
                            }
                        }
                    }
                }
                else
                {
                    samplingBar[i] = samplingBar[i] / mappingCount[i];
                }
            }

            // 截断边缘数据（保留中间 80%）
            int originalLen = samplingLen;
            samplingLen = (int)(samplingLen * 0.8);
            int startIdx = (int)(originalLen * 0.1);

            // 计算导数得到 LSF
            double[] deSampling = new double[samplingLen];
            for (int i = startIdx, j = 1; j < samplingLen && (i + 1) < originalLen; i++, j++)
            {
                deSampling[j] = samplingBar[i + 1] - samplingBar[i];
            }

            return deSampling;
        }

        #endregion

        #region Hamming 窗

        /// <summary>
        /// 应用 Hamming 窗以减少频谱泄漏
        /// </summary>
        private double[] ApplyHammingWindow(double[] deSampling, int samplingLen)
        {
            double[] result = new double[samplingLen];

            // 找到峰值位置
            double maxVal = 0;
            int leftLoc = -1;
            int rightLoc = -1;

            for (int i = 0; i < samplingLen; i++)
            {
                if (Math.Abs(deSampling[i]) > Math.Abs(maxVal))
                {
                    maxVal = deSampling[i];
                }
            }

            for (int i = 0; i < samplingLen; i++)
            {
                if (Math.Abs(deSampling[i] - maxVal) < 0.0001)
                {
                    if (leftLoc < 0)
                    {
                        leftLoc = i;
                    }
                    rightLoc = i;
                }
            }

            // 将峰值移到中心
            int peakOffset = (rightLoc + leftLoc) / 2 - samplingLen / 2;

            if (peakOffset != 0)
            {
                for (int i = 0; i < samplingLen; i++)
                {
                    int newIndex = i - peakOffset;
                    if (newIndex >= 0 && newIndex < samplingLen)
                    {
                        result[newIndex] = deSampling[i];
                    }
                }
            }
            else
            {
                Array.Copy(deSampling, result, samplingLen);
            }

            // 应用 Hamming 窗
            for (int i = 0; i < samplingLen; i++)
            {
                double window = 0.54 - 0.46 * Math.Cos(2 * PI * i / (samplingLen - 1));
                result[i] = result[i] * window;
            }

            return result;
        }

        #endregion

        #region DFT 计算

        /// <summary>
        /// 离散傅里叶变换计算 MTF
        /// </summary>
        private double[] ComputeDFT(double[] data, int size)
        {
            double[] result = new double[size];

            // 手动实现 DFT（兼容性更好）
            int halfSize = size / 2;
            for (int k = 0; k < halfSize; k++)
            {
                double realPart = 0;
                double imagPart = 0;

                for (int n = 0; n < size; n++)
                {
                    double angle = 2 * PI * k * n / size;
                    realPart += data[n] * Math.Cos(angle);
                    imagPart -= data[n] * Math.Sin(angle);
                }

                result[k] = Math.Sqrt(realPart * realPart + imagPart * imagPart);
            }

            // 归一化
            double maxData = 0;
            for (int i = 0; i < size; i++)
            {
                if (result[i] != 0)
                {
                    maxData = result[i];
                    break;
                }
            }

            if (maxData > 0)
            {
                for (int i = 0; i < size; i++)
                {
                    result[i] = result[i] / maxData;
                }
            }

            return result;
        }

        #endregion

        #region MTF50 计算

        /// <summary>
        /// 查找 MTF50（MTF 降至 0.5 时的频率）
        /// </summary>
        private double FindMTF50()
        {
            if (MTF == null || Frequencies == null)
            {
                return 0;
            }

            int length = Math.Min(MTF.Length, Frequencies.Length);

            for (int i = 1; i < length; i++)
            {
                if (MTF[i] <= 0.5 && MTF[i - 1] > 0.5)
                {
                    // 线性插值
                    double ratio = (0.5 - MTF[i]) / (MTF[i - 1] - MTF[i]);
                    return Frequencies[i] - ratio * (Frequencies[i] - Frequencies[i - 1]);
                }
            }

            // MTF 从未降到 0.5 以下
            return length > 0 ? Frequencies[length - 1] : 0;
        }

        #endregion

        #region 辅助方法

        /// <summary>
        /// 将 MTF 数据导出为 CSV
        /// </summary>
        public void ExportToCsv(string filePath)
        {
            if (MTF == null || Frequencies == null)
            {
                return;
            }

            using (var writer = new System.IO.StreamWriter(filePath))
            {
                writer.WriteLine("Frequency,MTF");
                int length = Math.Min(MTF.Length, Frequencies.Length);
                for (int i = 0; i < length; i++)
                {
                    writer.WriteLine(string.Format("{0:F6},{1:F6}", Frequencies[i], MTF[i]));
                }
            }
        }

        /// <summary>
        /// 获取 MTF 结果摘要
        /// </summary>
        public string GetSummary()
        {
            return string.Format(
                "边缘角度: {0:F2}°\n" +
                "MTF50: {1:F4} cycles/pixel\n" +
                "边缘斜率: {2:F4}\n" +
                "边缘截距: {3:F4}",
                EdgeAngle, MTF50, EdgeSlope, EdgeIntercept);
        }

        #endregion
    }
}