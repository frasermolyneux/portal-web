namespace XtremeIdiots.Portal.Web.Helpers;

public static class ForumPagination
{
    public const int MaxTake = 200;

    public static bool IsValid(int offset, int take) => offset >= 0 && take is > 0 and <= MaxTake;

    public static int? NextOffset(int offset, int take, int count) => offset < count && take < count - offset ? offset + take : null;
}
