// Command-line interface.
using System;
using System.Collections.Generic;
using System.Globalization;

static class Program
{
    const string Usage =
        "rzmouse get                      show current settings\n" +
        "rzmouse dpi <x> [y]              set DPI (100-50000; the limit depends on the mouse)\n" +
        "rzmouse stages <dpi> [dpi ...]   set 1-5 DPI-button stages, activating the first\n" +
        "rzmouse poll <hz>                set polling rate (125, 500, 1000; some mice also 2000, 4000, 8000)";

    static int Main(string[] args)
    {
        try
        {
            Action<Mouse> command = Parse(args);
            using (Mouse mouse = Mouse.Open())
            {
                command(mouse);
                Show(mouse.Read());
            }
            return 0;
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message + "\n\n" + Usage);
            return 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    static Action<Mouse> Parse(string[] args)
    {
        string name = args.Length == 0 ? "" : args[0];
        int count = args.Length - 1;

        if (name == "get" && count == 0)
            return delegate { };

        if (name == "dpi" && (count == 1 || count == 2))
        {
            int x = ParseDpi(args[1]);
            int y = count == 2 ? ParseDpi(args[2]) : x;
            return m => m.SetDpi(x, y);
        }

        if (name == "stages" && count >= 1 && count <= Mouse.MaxStages)
        {
            int[] stages = new int[count];
            for (int i = 0; i < count; i++)
                stages[i] = ParseDpi(args[i + 1]);
            return m => m.SetStages(stages, stages, 1);
        }

        if (name == "poll" && count == 1)
        {
            int hz = ParseInt(args[1]);
            return m => m.SetPoll(hz);
        }

        throw new ArgumentException("invalid command");
    }

    static int ParseInt(string text)
    {
        int value;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
            throw new ArgumentException("not a whole number: " + text);
        return value;
    }

    static int ParseDpi(string text)
    {
        int dpi = ParseInt(text);
        if (dpi < Mouse.MinDpi || dpi > Mouse.MaxDpi)
            throw new ArgumentException("DPI out of range: " + dpi);
        return dpi;
    }

    static void Show(MouseState state)
    {
        Console.WriteLine("Mouse:   " + state.Name);
        Console.WriteLine("DPI:     " + state.DpiX + " x " + state.DpiY);
        if (state.StagesX != null)
        {
            List<string> stages = new List<string>();
            for (int i = 0; i < state.StagesX.Length; i++)
            {
                int x = state.StagesX[i], y = state.StagesY[i];
                stages.Add(x == y ? x.ToString() : x + "x" + y);
            }
            Console.WriteLine("Stages:  " + string.Join(", ", stages) + " (active: " + state.ActiveStage + ")");
        }
        if (state.Rates.Length > 0)
            Console.WriteLine("Polling: " + state.PollRate + " Hz (supports " + string.Join(", ", state.Rates) + ")");
    }
}
