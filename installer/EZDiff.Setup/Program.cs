// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

namespace EZDiff.Setup;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm());
    }
}

