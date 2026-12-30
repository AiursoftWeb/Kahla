namespace Aiursoft.Kahla.Services.FileStorage;

/// <summary>
/// Provides functionality to calculate size based on powers of two.
/// </summary>
/// <remarks>
/// This class is used to compute size values by finding the smallest
/// power of two that is greater than or equal to the input.
/// </remarks>
public static class SizeCalculator
{
    public const int MaxSize = 0x800; // 2048

    private static IEnumerable<int> GetTwoPowers()
    {
        yield return 0;

        // 2048
        for (var i = 1; i <= MaxSize; i *= 2)
        {
            yield return i;
        }
    }

    /// <summary>
    /// Calculates the smallest power of two that is greater than or equal to the specified input value,
    /// capped at <see cref="MaxSize"/> (2048) to prevent memory exhaustion from oversized resize requests.
    /// </summary>
    /// <param name="input">The input integer for which the smallest greater or equal power of two is to be calculated.</param>
    /// <returns>The smallest power of two that is greater than or equal to the input value, capped at 2048.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the calculation fails due to unexpected conditions.</exception>
    public static int Ceiling(int input)
    {
        if (input >= MaxSize)
        {
            return MaxSize;
        }

        foreach (var optional in GetTwoPowers())
        {
            if (optional >= input)
            {
                return optional;
            }
        }

        // Logic shall not reach here.
        throw new InvalidOperationException($"Image size calculation failed with input: {input}.");
    }
}
