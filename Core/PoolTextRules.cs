using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RandomDrawer
{
    /// <summary>
    /// 卡池文本规则。
    /// 卡池数据（data.txt / data.lock）以空格、Tab、全角空格分隔列，
    /// 历史记录（history.txt）以「|」和 Tab 分隔字段，
    /// 所以这些符号如果出现在名称或数值里，表格和历史记录就会错位、甚至整行显示异常。
    /// </summary>
    internal static class PoolTextRules
    {
        /// <summary>卡池数据与历史记录中不可用的符号。</summary>
        public static readonly char[] IllegalChars = { '|', '\t', '\r', '\n', ' ', '\u3000' };

        /// <summary>用一句话列出所有不可用符号（用于提示框）。</summary>
        public static string IllegalCharsText =>
            LocalizationService.Get("PoolTextRules.IllegalChars");

        /// <summary>当前界面语言的「抽取对象」列名。</summary>
        public static string ObjectHeader => LocalizationService.Get("Pool.Column.Object");

        /// <summary>当前界面语言的「分类」列名。</summary>
        public static string CategoryHeader => LocalizationService.Get("Pool.Column.Category");

        /// <summary>当前界面语言的「概率」列名。</summary>
        public static string ProbabilityHeader => LocalizationService.Get("Pool.Column.Probability");

        /// <summary>当前界面语言的「序号」列名。</summary>
        public static string IndexHeader => LocalizationService.Get("Pool.Column.Index");

        // 中文与英文列名同时识别：用户切换界面语言后，旧卡池里已有的数据仍按关键列处理。
        private const string ObjectHeaderZh = "抽取对象";
        private const string CategoryHeaderZh = "分类";
        private const string ProbabilityHeaderZh = "概率";
        private const string IndexHeaderZh = "序号";
        private const string ObjectHeaderEn = "Object";
        private const string CategoryHeaderEn = "Category";
        private const string ProbabilityHeaderEn = "Probability";
        private const string IndexHeaderEn = "Index";

        private static bool HeaderEquals(string header, string current, string zh, string en)
        {
            string h = (header ?? "").Trim();
            if (h.Length == 0) return false;
            return string.Equals(h, current, StringComparison.Ordinal)
                   || string.Equals(h, zh, StringComparison.Ordinal)
                   || string.Equals(h, en, StringComparison.Ordinal);
        }

        public static bool IsObjectHeader(string header) => HeaderEquals(header, ObjectHeader, ObjectHeaderZh, ObjectHeaderEn);
        public static bool IsCategoryHeader(string header) => HeaderEquals(header, CategoryHeader, CategoryHeaderZh, CategoryHeaderEn);
        public static bool IsProbabilityHeader(string header) => HeaderEquals(header, ProbabilityHeader, ProbabilityHeaderZh, ProbabilityHeaderEn);
        public static bool IsIndexHeader(string header) => HeaderEquals(header, IndexHeader, IndexHeaderZh, IndexHeaderEn);

        public static int IndexOfObject(IList<string> headers)
        {
            if (headers == null) return -1;
            for (int i = 0; i < headers.Count; i++)
                if (IsObjectHeader(headers[i])) return i;
            return -1;
        }

        public static int IndexOfCategory(IList<string> headers)
        {
            if (headers == null) return -1;
            for (int i = 0; i < headers.Count; i++)
                if (IsCategoryHeader(headers[i])) return i;
            return -1;
        }

        public static int IndexOfProbability(IList<string> headers)
        {
            if (headers == null) return -1;
            for (int i = 0; i < headers.Count; i++)
                if (IsProbabilityHeader(headers[i])) return i;
            return -1;
        }

        public static int IndexOfIndex(IList<string> headers)
        {
            if (headers == null) return -1;
            for (int i = 0; i < headers.Count; i++)
                if (IsIndexHeader(headers[i])) return i;
            return -1;
        }

        /// <summary>Windows 文件名里不可用的符号（用于卡池名称提示）。</summary>
        public static string InvalidFileNameCharsText => "\\  /  :  *  ?  \"  <  >  |";

        /// <summary>返回第一个不可用符号；没有则返回 '\0'。</summary>
        public static char FirstIllegalChar(string text)
        {
            if (string.IsNullOrEmpty(text)) return '\0';
            foreach (char c in text)
            {
                if (Array.IndexOf(IllegalChars, c) >= 0) return c;
            }
            return '\0';
        }

        /// <summary>单个符号的中文说明。</summary>
        public static string Describe(char c)
        {
            switch (c)
            {
                case '|': return LocalizationService.Get("PoolTextRules.Desc.Pipe");
                case '\t': return LocalizationService.Get("PoolTextRules.Desc.Tab");
                case '\r': return LocalizationService.Get("PoolTextRules.Desc.Cr");
                case '\n': return LocalizationService.Get("PoolTextRules.Desc.Lf");
                case ' ': return LocalizationService.Get("PoolTextRules.Desc.Space");
                case '\u3000': return LocalizationService.Get("PoolTextRules.Desc.FullWidthSpace");
                default: return c.ToString();
            }
        }

        /// <summary>把若干符号合并成「|（竖线）、半角空格」这样的文本。</summary>
        public static string DescribeList(IEnumerable<char> chars)
        {
            if (chars == null) return "";
            var list = chars.Distinct()
                             .OrderBy(c => Array.IndexOf(IllegalChars, c))
                             .Select(Describe);
            return string.Join("、", list);
        }

        /// <summary>名称里是否含有 Windows 不允许的字符。</summary>
        public static bool HasInvalidFileNameChar(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
        }

        /// <summary>
        /// 检查整张数据表是否含有不可用符号。
        /// 返回 true 表示内容合法；返回 false 时 report 为提示文本（只说明符号，不逐条列举）。
        /// </summary>
        public static bool TryBuildIssueReport(System.Data.DataTable dt, out string report)
        {
            report = "";
            if (dt == null || dt.Columns.Count == 0) return true;

            foreach (System.Data.DataColumn column in dt.Columns)
            {
                if (FirstIllegalChar(column.ColumnName) != '\0')
                {
                    report = BuildIssueReport();
                    return false;
                }
            }

            foreach (System.Data.DataRow row in dt.Rows)
            {
                foreach (object cell in row.ItemArray)
                {
                    if (FirstIllegalChar(cell?.ToString() ?? "") != '\0')
                    {
                        report = BuildIssueReport();
                        return false;
                    }
                }
            }

            return true;
        }

        public static string BuildIssueReport() =>
            LocalizationService.Get("PoolTextRules.IssueHeader")
            + IllegalCharsText;
    }
}
