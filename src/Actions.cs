using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Fanak
{
    internal enum ActionGroup { Format, Edit, More }

    // Wording and grouping of every menu action, shared by the radial menu and the action window.
    internal static class ActionInfo
    {
        // Above this many sectors the labels shrink and the targets get hard to hit during a drag.
        internal const int MaxSectors = 9;

        private static readonly HashSet<string> EditActions = new HashSet<string>
        {
            Converter.CropAction, Converter.DpiAction, Converter.FigureAction, Converter.ImageToolsAction, Converter.SignatureAction, "BACKGROUND", "HALF",
            Converter.MergeAction, Converter.PageEditAction, Converter.PdfSignAction, Converter.CompressAction, Converter.PasswordAction, Converter.SearchableAction, "PDFSPLIT",
            "HD720", "HD1080", "VIDCOMPRESS", "MUTE"
        };

        private static readonly HashSet<string> Primary = new HashSet<string>
        {
            "PNG", "JPG", "TIFF", "PDF", "MD", "PDFDOCX",
            Converter.CropAction, Converter.FigureAction, Converter.DpiAction, Converter.ImageToolsAction,
            Converter.MergeAction, Converter.PageEditAction, Converter.PdfSignAction, Converter.CompressAction, Converter.PasswordAction, Converter.SearchableAction,
            "MP4", "VIDGIF", "MP3", "HD720", "HD1080", "VIDCOMPRESS", "MUTE"
        };

        // For a PDF, page images other than PNG and the DPI window are one step further away.
        private static readonly HashSet<string> SecondaryForPdf = new HashSet<string> { "JPG", "TIFF", Converter.DpiAction, Converter.FigureAction };

        internal static ActionGroup GroupOf(string action)
        {
            if (action == Converter.MoreAction) return ActionGroup.More;
            return EditActions.Contains(action) ? ActionGroup.Edit : ActionGroup.Format;
        }

        internal static List<string> Sectors(IList<string> all, bool pdfOnly)
        {
            if (all.Count <= MaxSectors) return all.ToList();
            var sectors = all.Where(a => Primary.Contains(a) && !(pdfOnly && SecondaryForPdf.Contains(a))).ToList();
            sectors.Add(Converter.MoreAction);
            return sectors;
        }

        // An ellipsis marks the actions that ask something first; the others start as soon as the file is dropped.
        internal static string Title(string action)
        {
            switch (action)
            {
                case "MD": return "Markdown";
                case "WEBP": return "WebP";
                case "WEBM": return "WebM";
                case "DOCX": return "Word";
                case "HWP": return "한글";
                case "XLSX": return "Excel";
                case "PDFDOCX": return "Word…";
                case "PDFTXT": return "텍스트";
                case "PDFSPLIT": return "쪽별 분할";
                case "HALF": return "50% 축소";
                case "BACKGROUND": return "AI 배경 제거…";
                case "VIDGIF": return "GIF";
                case "FRAME": return "첫 프레임";
                case Converter.CropAction: return "자르기…";
                case Converter.DpiAction: return "DPI…";
                case Converter.FigureAction: return "논문 그림…";
                case Converter.ImageToolsAction: return "이미지 도구…";
                case Converter.SignatureAction: return "서명 추출…";
                case Converter.MergeAction: return "병합…";
                case Converter.PageEditAction: return "페이지 편집…";
                case Converter.PdfSignAction: return "서명 삽입…";
                case Converter.CompressAction: return "압축…";
                case Converter.PasswordAction: return "암호…";
                case Converter.SearchableAction: return "검색 가능한 PDF…";
                case Converter.MoreAction: return "더 보기…";
                default: return Converter.Label(action);
            }
        }

        // Short enough for a wedge. The centre of the menu shows the full title.
        internal static string SectorLabel(string action)
        {
            switch (action)
            {
                case "MD": return "MD";
                case "BACKGROUND": return "배경 제거";
                case Converter.SearchableAction: return "글자 인식";
                default: return Title(action).TrimEnd('…');
            }
        }

        // From the icon font that comes with Windows. Formats have none: their name says more than a picture would.
        internal static string Icon(string action)
        {
            switch (action)
            {
                case Converter.CropAction: return "\uE7A8";
                case Converter.FigureAction: return "\uE9D2";
                case Converter.ImageToolsAction: return "\uE90F";
                case Converter.DpiAction: return "\uE740";
                case Converter.SignatureAction: return "\uEE56";
                case "BACKGROUND": return "\uE8C6";
                case "HALF":
                case Converter.ImageCompressAction: return "\uE73F";
                case Converter.ResizeAction: return "\uE740";
                case Converter.OcrAction: return "\uE721";
                case Converter.MergeAction:
                case Converter.ImageMergeAction: return "\uE8C8";
                case Converter.PageEditAction: return "\uE8A5";
                case Converter.PdfSignAction: return "\uE70F";
                case Converter.CompressAction: return "\uE73F";
                case Converter.PasswordAction: return "\uE72E";
                case Converter.SearchableAction: return "\uE721";
                case "PDFSPLIT": return "\uE8A9";
                case "VIDCOMPRESS": return "\uE73F";
                case "MUTE": return "\uE74F";
                case Converter.MoreAction: return "\uE712";
                default: return null;
            }
        }

        internal static string Description(string action, bool pdf)
        {
            switch (action)
            {
                case "PNG": case "JPG": case "TIFF": return pdf ? "페이지마다 " + action + "로 저장" : action + " 이미지로 저장";
                case "BMP": case "GIF": case "WEBP": case "HEIC": return Title(action) + " 이미지로 저장";
                case "PDF": return "PDF 문서로 저장";
                case "MD": return "글·표·그림을 Markdown으로";
                case "DOCX": return "Word 문서로 저장";
                case "HWP": return "한글 문서로 저장";
                case "XLSX": return "Excel 표로 저장";
                case "PDFDOCX": return "편집용 또는 원본 배치";
                case "PDFTXT": return "글자만 추출 (스캔은 OCR)";
                case "PDFSPLIT": return "페이지마다 PDF로 저장";
                case "HALF": return "픽셀 수를 절반으로";
                case "BACKGROUND": return "피사체만 투명 PNG로";
                case "VIDGIF": return "움직이는 GIF로 저장";
                case "FRAME": return "첫 화면을 PNG로 저장";
                case "HD720": case "HD1080": return Title(action) + " 이하 MP4로 축소";
                case "VIDCOMPRESS": return "영상 용량 줄이기 (MP4)";
                case "MUTE": return "소리를 뺀 MP4로 저장";
                case "MP3": case "WAV": return action + " 소리로 저장";
                case "MP4": case "MOV": case "WEBM": return Title(action) + " 영상으로 저장";
                case Converter.CropAction: return "영역을 지정해 자르기";
                case Converter.DpiAction: return pdf ? "해상도 정해 이미지로" : "해상도 값 바꾸기";
                case Converter.FigureAction: return "인쇄 폭·DPI에 맞춰 저장";
                case Converter.ImageToolsAction: return "크기·압축·OCR·병합";
                case Converter.SignatureAction: return "배경을 지운 서명 PNG";
                case Converter.MergeAction: return "순서를 정해 한 파일로";
                case Converter.PageEditAction: return "순서·회전·삭제·추출";
                case Converter.PdfSignAction: return "위치·크기를 정해 넣기";
                case Converter.CompressAction: return "PDF 용량 줄이기";
                case Converter.PasswordAction: return "암호 해제 또는 설정";
                case Converter.SearchableAction: return "스캔본 글자 검색·복사";
                case Converter.MoreAction: return "나머지 작업을 창에서 선택";
                default: return Title(action);
            }
        }
    }

    // The order File Explorer shows, so scan2 comes before scan10.
    internal sealed class NaturalOrder : IComparer<string>
    {
        internal static readonly NaturalOrder Instance = new NaturalOrder();

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string left, string right);

        public int Compare(string left, string right)
        {
            return StrCmpLogicalW(left ?? "", right ?? "");
        }
    }
}
