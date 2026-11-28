namespace DirTrail.Services;

internal sealed record WindowPlacementSettings(
    int X, int Y, int Width, int Height, double Scale, bool Maximized,
    int WorkX, int WorkY, int WorkWidth, int WorkHeight);
