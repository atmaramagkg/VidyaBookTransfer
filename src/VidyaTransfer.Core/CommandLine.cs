namespace VidyaTransfer.Core;

/// <summary>Command-line interface, matching the Python tool's list/export/import commands.</summary>
public static class CommandLine
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            return args[0] switch
            {
                "list" => List(args, stdout, stderr),
                "export" => Export(args, stdout, stderr),
                "import" => Import(args, stdout, stderr),
                "help" or "--help" or "-h" => Help(stdout),
                _ => Usage(stderr),
            };
        }
        catch (VidyaTransferException ex)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine("canceled");
            return 1;
        }
        catch (Exception ex)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int List(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length != 2)
            return Usage(stderr);

        var service = new TransferService();
        foreach (var book in service.ListBooks(args[1]))
            stdout.WriteLine($"{book.Id,7}  {book.UrlPath,40} {book.Title}  [{book.Entries}]");
        return 0;
    }

    private static int Export(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length != 4)
            return Usage(stderr);

        var service = new TransferService();
        var result = service.Export(args[1], args[2], args[3]);
        stdout.WriteLine(result.Message);
        return PrintValidation(result.Problems, stdout);
    }

    private static int Import(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? sourceBook = null, into = null, parent = null, after = null, output = null;
        var replaceStub = false;
        var inPlace = false;
        var positional = new List<string>();

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--book" when i + 1 < args.Length:
                    sourceBook = args[++i];
                    break;
                case "--into" when i + 1 < args.Length:
                    into = args[++i];
                    break;
                case "--parent" when i + 1 < args.Length:
                    parent = args[++i];
                    break;
                case "--after" when i + 1 < args.Length:
                    after = args[++i];
                    break;
                case "-o" or "--out" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--replace-stub":
                    replaceStub = true;
                    break;
                case "--inplace":
                    inPlace = true;
                    break;
                default:
                    if (args[i].StartsWith('-'))
                        return Usage(stderr);
                    positional.Add(args[i]);
                    break;
            }
        }

        if (positional.Count != 2)
            return Usage(stderr);

        var source = positional[0];
        var target = positional[1];
        output ??= Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(target)) ?? string.Empty,
            Path.GetFileNameWithoutExtension(target) + "_merged.vidya");

        var service = new TransferService();
        var result = service.Import(source, target, output, sourceBook, into, parent, replaceStub, inPlace, after: after);
        foreach (var line in result.Log)
            stdout.WriteLine(line);
        stdout.WriteLine(result.Message);

        // Python filters this warning on import; new nodes are checked individually anyway.
        var problems = result.Problems.Where(p => p != "tree nodes missing from search_index").ToList();
        return PrintValidation(problems, stdout);
    }

    private static int PrintValidation(IReadOnlyList<string> problems, TextWriter stdout)
    {
        if (problems.Count == 0)
        {
            stdout.WriteLine("validation: OK");
            return 0;
        }

        stdout.WriteLine("validation problems: " + string.Join("; ", problems));
        return 2;
    }

    private static int Usage(TextWriter stderr)
    {
        stderr.WriteLine("""
            usage:
              VidyaTransfer list   LIB.vidya
              VidyaTransfer export LIB.vidya BOOK OUT.vidya
              VidyaTransfer import SRC.vidya TARGET.vidya (--into BOOK | --parent ITEM | --after BOOK)
                                   [--book BOOK] [-o OUT.vidya] [--replace-stub] [--inplace]
              VidyaTransfer gui

            BOOK / ITEM is an item id or a url_path such as radha-krsna/ssk.
            """);
        return 2;
    }

    private static int Help(TextWriter stdout)
    {
        stdout.WriteLine("""
            Vidya book transfer - move ONE book between .vidya files.

              list     LIB.vidya
              export   LIB.vidya BOOK OUT.vidya
              import   SRC.vidya TARGET.vidya --into BOOK | --parent ITEM | --after BOOK
                       [--book BOOK] [-o OUT.vidya] [--replace-stub] [--inplace]
              gui      open the desktop window (same as no arguments)

            The target library is never modified in place unless --inplace is given;
            the default result file is <target>_merged.vidya.
            """);
        return 0;
    }
}
