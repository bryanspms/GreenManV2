namespace GreenMan.Core.Audio;

public static class SpeechSpeed
{
    public const double Minimum = 0.5;
    public const double Maximum = 2.0;
    public const double Normal = 1.0;

    public static double Validate(double speed)
    {
        if (!double.IsFinite(speed) || speed < Minimum || speed > Maximum)
            throw new ArgumentOutOfRangeException(nameof(speed), "Speech speed must be between 0.5 and 2.0.");
        return speed;
    }

    public static int EspeakWordsPerMinute(double speed) =>
        (int)Math.Round(175 * Validate(speed), MidpointRounding.AwayFromZero);

    public static int WindowsRate(double speed) =>
        (int)Math.Round(5 * Math.Log2(Validate(speed)), MidpointRounding.AwayFromZero);
}
