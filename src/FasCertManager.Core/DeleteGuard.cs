namespace FasCertManager.Core;

/// <summary>Extra safety for bulk deletes: above the threshold the user must type the number of certificates first.</summary>
public static class DeleteGuard
{
    public const int Threshold = 5;   // more than this many certificates -> typed confirmation

    public static bool RequiresTypedConfirmation(int count) => count > Threshold;

    public static bool IsConfirmed(int count, string? typed)
        => !RequiresTypedConfirmation(count) || (typed ?? "").Trim() == count.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
