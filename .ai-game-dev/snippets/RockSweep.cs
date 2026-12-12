using System.Threading.Tasks;
using UnityEngine;

public static class RockSweep
{
    /// Places the player, lets the scene frame switch, and places it again.
    public static async Task<string> Go(float theta, float az, float pitch, float spin = 0f)
    {
        RockViews.Place(theta, az, pitch, spin: spin);
        for (int i = 0; i < 90; i++) await Task.Yield();
        var log = RockViews.Place(theta, az, pitch, spin: spin);
        for (int i = 0; i < 30; i++) await Task.Yield();
        return log;
    }

    public static async Task<string> Run(float theta, float az, float pitch)
    {
        var log = RockViews.Place(theta, az, pitch);
        for (int i = 0; i < 90; i++) await Task.Yield();
        RockViews.Measure();
        for (int i = 0; i < 5; i++) await Task.Yield();
        string m = RockViews.Measure();
        return $"theta {theta} az {az}: {log}; {m}";
    }
}
