using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 用 pdfium 把 PDF 页面渲染成位图,让 AI 能"看到"图纸/手册。
    /// pdfium.dll(x64)放在程序目录,由安装包一起分发。
    /// </summary>
    internal static class PdfRenderer
    {
        private const int RenderAnnot = 1;
        private static readonly object Sync = new object();
        private static bool _initialized;

        [DllImport("pdfium.dll", EntryPoint = "FPDF_InitLibrary", CallingConvention = CallingConvention.Cdecl)]
        private static extern void FPDF_InitLibrary();

        [DllImport("pdfium.dll", EntryPoint = "FPDF_LoadMemDocument", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr FPDF_LoadMemDocument(IntPtr dataBuf, int size,
            [MarshalAs(UnmanagedType.LPStr)] string password);

        [DllImport("pdfium.dll", EntryPoint = "FPDF_GetPageCount", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FPDF_GetPageCount(IntPtr document);

        [DllImport("pdfium.dll", EntryPoint = "FPDF_LoadPage", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);

        [DllImport("pdfium.dll", EntryPoint = "FPDF_GetPageWidthF", CallingConvention = CallingConvention.Cdecl)]
        private static extern float FPDF_GetPageWidthF(IntPtr page);

        [DllImport("pdfium.dll", EntryPoint = "FPDF_GetPageHeightF", CallingConvention = CallingConvention.Cdecl)]
        private static extern float FPDF_GetPageHeightF(IntPtr page);

        [DllImport("pdfium.dll", EntryPoint = "FPDFBitmap_Create", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);

        [DllImport("pdfium.dll", EntryPoint = "FPDFBitmap_FillRect", CallingConvention = CallingConvention.Cdecl)]
        private static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

        [DllImport("pdfium.dll", EntryPoint = "FPDFBitmap_GetStride", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FPDFBitmap_GetStride(IntPtr bitmap);

        [DllImport("pdfium.dll", EntryPoint = "FPDFBitmap_GetBuffer", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

        [DllImport("pdfium.dll", EntryPoint = "FPDF_RenderPageBitmap", CallingConvention = CallingConvention.Cdecl)]
        private static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY,
            int sizeX, int sizeY, int rotate, int flags);

        [DllImport("pdfium.dll", EntryPoint = "FPDF_ClosePage", CallingConvention = CallingConvention.Cdecl)]
        private static extern void FPDF_ClosePage(IntPtr page);

        [DllImport("pdfium.dll", EntryPoint = "FPDF_CloseDocument", CallingConvention = CallingConvention.Cdecl)]
        private static extern void FPDF_CloseDocument(IntPtr document);

        [DllImport("pdfium.dll", EntryPoint = "FPDFBitmap_Destroy", CallingConvention = CallingConvention.Cdecl)]
        private static extern void FPDFBitmap_Destroy(IntPtr bitmap);

        public static int GetPageCount(string filePath)
        {
            lock (Sync)
            {
                IntPtr buffer;
                IntPtr document = LoadDocument(filePath, out buffer);
                try
                {
                    return FPDF_GetPageCount(document);
                }
                finally
                {
                    FPDF_CloseDocument(document);
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        /// <summary>渲染前 maxPages 页,宽度按 maxWidth 缩放,最大 2 倍。</summary>
        public static List<Bitmap> RenderPages(string filePath, int maxPages, int maxWidth)
        {
            lock (Sync)
            {
                IntPtr buffer;
                IntPtr document = LoadDocument(filePath, out buffer);
                try
                {
                    int pageCount = FPDF_GetPageCount(document);
                    int count = Math.Min(Math.Max(pageCount, 0), Math.Max(maxPages, 1));
                    List<Bitmap> pages = new List<Bitmap>();
                    for (int i = 0; i < count; i++)
                    {
                        Bitmap page = RenderPage(document, i, maxWidth);
                        if (page != null)
                        {
                            pages.Add(page);
                        }
                    }

                    return pages;
                }
                finally
                {
                    FPDF_CloseDocument(document);
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        /// <summary>渲染第一页,用于界面缩略图。</summary>
        public static Bitmap RenderFirstPage(string filePath, int maxWidth)
        {
            List<Bitmap> pages = RenderPages(filePath, 1, maxWidth);
            if (pages.Count == 0)
            {
                return null;
            }

            Bitmap first = pages[0];
            for (int i = 1; i < pages.Count; i++)
            {
                pages[i].Dispose();
            }

            return first;
        }

        private static IntPtr LoadDocument(string filePath, out IntPtr buffer)
        {
            if (!_initialized)
            {
                FPDF_InitLibrary();
                _initialized = true;
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            buffer = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, buffer, bytes.Length);

            IntPtr document = FPDF_LoadMemDocument(buffer, bytes.Length, null);
            if (document == IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
                throw new InvalidOperationException("PDF 打不开,可能已加密或文件损坏。");
            }

            return document;
        }

        private static Bitmap RenderPage(IntPtr document, int pageIndex, int maxWidth)
        {
            IntPtr page = FPDF_LoadPage(document, pageIndex);
            if (page == IntPtr.Zero)
            {
                return null;
            }

            IntPtr bitmap = IntPtr.Zero;
            try
            {
                float pageWidth = FPDF_GetPageWidthF(page);
                float pageHeight = FPDF_GetPageHeightF(page);
                if (pageWidth <= 0 || pageHeight <= 0)
                {
                    return null;
                }

                double scale = Math.Min(Math.Max(maxWidth, 400) / pageWidth, 2.0);
                int width = Math.Max(1, (int)Math.Round(pageWidth * scale));
                int height = Math.Max(1, (int)Math.Round(pageHeight * scale));

                bitmap = FPDFBitmap_Create(width, height, 0);
                if (bitmap == IntPtr.Zero)
                {
                    return null;
                }

                FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, RenderAnnot);

                IntPtr source = FPDFBitmap_GetBuffer(bitmap);
                int sourceStride = FPDFBitmap_GetStride(bitmap);

                Bitmap result = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                BitmapData data = result.LockBits(new Rectangle(0, 0, width, height),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    byte[] row = new byte[width * 4];
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(new IntPtr(source.ToInt64() + y * sourceStride), row, 0, row.Length);
                        Marshal.Copy(row, 0, new IntPtr(data.Scan0.ToInt64() + y * data.Stride), row.Length);
                    }
                }
                finally
                {
                    result.UnlockBits(data);
                }

                return result;
            }
            finally
            {
                if (bitmap != IntPtr.Zero)
                {
                    FPDFBitmap_Destroy(bitmap);
                }

                FPDF_ClosePage(page);
            }
        }
    }
}
