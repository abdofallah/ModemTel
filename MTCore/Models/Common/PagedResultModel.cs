namespace MTCore.Models.Common
{
    public class PagedResultModel<T>
    {
        public List<T> Items { get; set; } = new List<T>();
        public long Total { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
    }
}
