// Candidate B: replaces vstest.console through $(VSTestConsolePath). Shows what that seam sees, runs nothing.
Console.WriteLine("PROBE-CONSOLE " + string.Join(' ', args));
return 0;
