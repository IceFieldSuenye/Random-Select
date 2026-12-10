using System;

namespace RandomDrawer
{
    /// <summary>页码输入校验：必须是 1 到总页数之间的整数，不做静默夹紧或自动跳转。</summary>
    public static class PagerInput
    {
        public static bool TryParse(string text, int totalPages, out int page)
        {
            page = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (!int.TryParse(text.Trim(), out page)) return false;
            return page >= 1 && page <= totalPages;
        }
    }
}
