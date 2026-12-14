using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace TiaOpennessController.Ui
{
    /// <summary>界面上的一个附件(照片或 PDF),缩略图给列表显示用。</summary>
    internal sealed class PromptAttachment
    {
        public string FilePath { get; set; }

        public string DisplayName { get; set; }

        public string Info { get; set; }

        public BitmapSource Thumb { get; set; }
    }

    /// <summary>
    /// 把照片和 PDF 变成送给视觉模型的图片:图片按长边压到 1400 像素,
    /// PDF 前 4 页用 pdfium 渲染成图,统一转 JPEG base64 的 data URL。
    /// </summary>
    internal static class AttachmentSupport
    {
        public const int MaxAttachments = 6;
        public const int MaxPdfPages = 4;
        public const int MaxImages = 8;

        public const string FileFilter =
            "可识别的附件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.pdf|" +
            "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|" +
            "PDF 文件|*.pdf";

        private const int SendWidth = 1400;
        private static readonly string[] ImageExtensions =
            { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        public static bool IsImage(string filePath)
        {
            string extension = Path.GetExtension(filePath);
            return Array.IndexOf(ImageExtensions, extension.ToLowerInvariant()) >= 0;
        }

        public static bool IsPdf(string filePath)
        {
            return string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>读取附件并生成缩略图;PDF 会顺带读出总页数。</summary>
        public static PromptAttachment Create(string filePath)
        {
            PromptAttachment item = new PromptAttachment
            {
                FilePath = filePath,
                DisplayName = Path.GetFileName(filePath)
            };

            if (IsPdf(filePath))
            {
                int pageCount = PdfRenderer.GetPageCount(filePath);
                int used = Math.Min(pageCount, MaxPdfPages);
                item.Info = pageCount > used
                    ? "PDF · 共 " + pageCount + " 页,发送前 " + used + " 页"
                    : "PDF · 共 " + pageCount + " 页";
                using (Bitmap first = PdfRenderer.RenderFirstPage(filePath, 220))
                {
                    item.Thumb = first == null ? null : ToBitmapSource(first);
                }

                return item;
            }

            if (!IsImage(filePath))
            {
                throw new InvalidOperationException("只支持图片(png/jpg/bmp/gif/tif)和 PDF。");
            }

            using (Bitmap bitmap = LoadBitmap(filePath))
            {
                item.Info = bitmap.Width + " × " + bitmap.Height;
                using (Bitmap small = Fit(bitmap, 220))
                {
                    item.Thumb = ToBitmapSource(small);
                }
            }

            return item;
        }

        /// <summary>把所有附件转成 data URL;任何一张失败都抛异常,避免带着残缺的图去生成。</summary>
        public static List<string> BuildDataUrls(IList<string> filePaths)
        {
            List<string> urls = new List<string>();
            List<string> errors = new List<string>();

            foreach (string filePath in filePaths)
            {
                if (urls.Count >= MaxImages)
                {
                    break;
                }

                try
                {
                    if (IsPdf(filePath))
                    {
                        List<Bitmap> pages = PdfRenderer.RenderPages(filePath, MaxPdfPages, SendWidth);
                        try
                        {
                            foreach (Bitmap page in pages)
                            {
                                if (urls.Count >= MaxImages)
                                {
                                    break;
                                }

                                urls.Add(ToDataUrl(page));
                            }
                        }
                        finally
                        {
                            foreach (Bitmap page in pages)
                            {
                                page.Dispose();
                            }
                        }
                    }
                    else if (IsImage(filePath))
                    {
                        using (Bitmap bitmap = LoadBitmap(filePath))
                        using (Bitmap resized = Fit(bitmap, SendWidth))
                        {
                            urls.Add(ToDataUrl(resized));
                        }
                    }
                    else
                    {
                        errors.Add(Path.GetFileName(filePath) + ":不支持的格式");
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(Path.GetFileName(filePath) + ":" + ex.Message);
                }
            }

            if (errors.Count > 0)
            {
                throw new InvalidOperationException("附件读取失败: " + string.Join(";", errors));
            }

            return urls;
        }

        /// <summary>在需求描述后面补一段附件说明,让模型先看图再写程序。</summary>
        public static string AppendAttachmentNote(string prompt, int imageCount)
        {
            if (imageCount <= 0)
            {
                return prompt;
            }

            return prompt +
                   "\n\n【附件】共 " + imageCount + " 张图片(照片或 PDF 页)。" +
                   "请先仔细读出图里的设备名称、I/O 点位、动作顺序和工艺参数,再按要求完成任务;" +
                   "图中看不清或没有标出的地方,按常规电气惯例合理假设,并在注释里说明。";
        }

        private static Bitmap LoadBitmap(string filePath)
        {
            // 先读进内存再解码,避免 Bitmap 长时间占用文件句柄
            byte[] bytes = File.ReadAllBytes(filePath);
            using (MemoryStream stream = new MemoryStream(bytes))
            {
                return new Bitmap(stream);
            }
        }

        /// <summary>按长边等比缩到 maxSize,小图不放大。</summary>
        private static Bitmap Fit(Bitmap source, int maxSize)
        {
            int longSide = Math.Max(source.Width, source.Height);
            if (longSide <= maxSize)
            {
                return Clone(source);
            }

            double scale = (double)maxSize / longSide;
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));

            Bitmap result = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics graphics = Graphics.FromImage(result))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.Clear(Color.White);
                graphics.DrawImage(source, 0, 0, width, height);
            }

            return result;
        }

        private static Bitmap Clone(Bitmap source)
        {
            Bitmap result = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
            using (Graphics graphics = Graphics.FromImage(result))
            {
                graphics.Clear(Color.White);
                graphics.DrawImage(source, 0, 0, source.Width, source.Height);
            }

            return result;
        }

        private static string ToDataUrl(Bitmap bitmap)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                ImageCodecInfo encoder = null;
                foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
                {
                    if (codec.FormatID == ImageFormat.Jpeg.Guid)
                    {
                        encoder = codec;
                        break;
                    }
                }

                if (encoder == null)
                {
                    bitmap.Save(stream, ImageFormat.Jpeg);
                }
                else
                {
                    using (EncoderParameters parameters = new EncoderParameters(1))
                    {
                        parameters.Param[0] = new EncoderParameter(Encoder.Quality, 82L);
                        bitmap.Save(stream, encoder, parameters);
                    }
                }

                return "data:image/jpeg;base64," + Convert.ToBase64String(stream.ToArray());
            }
        }

        private static BitmapSource ToBitmapSource(Bitmap bitmap)
        {
            IntPtr handle = bitmap.GetHbitmap();
            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero,
                    Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(handle);
            }
        }
    }
}
