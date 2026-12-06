using System;

namespace DirTrail.Services;

internal static class SettingsPreferenceUpdate
{
    // Navigation/window state can change while an independent settings window saves.
    // Revert only this edit's properties, and never overwrite a newer value.
    internal static AppPreferences Rollback(AppPreferences current, AppPreferences previous, AppPreferences attempted)
    {
        var result = current with { };
        foreach (var property in typeof(AppPreferences).GetProperties())
        {
            if (!property.CanWrite) continue;
            object? before = property.GetValue(previous), after = property.GetValue(attempted);
            if (!Equals(before, after) && Equals(property.GetValue(current), after)) property.SetValue(result, before);
        }
        return result;
    }
}
