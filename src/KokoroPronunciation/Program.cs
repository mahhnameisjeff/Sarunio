// kokoro-pronunciation: turns text into the sounds that Kokoro voices understand.
// Copyright (c) 2026 mahhnameisjeff
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text;
using KokoroPronunciation;

if (args.Length > 0)
{
    Console.WriteLine("""
        Turns text into the sounds that Kokoro voices understand.

        Give it lines like "en-US Good evening." on its input. For each line it writes one line with the sounds.
        Languages: en-US, en-GB, es-ES, fr-FR, hi-IN, it-IT, ja-JP, pt-BR, zh-CN.

        This program is free software under the GNU General Public License, version 3. It comes with no warranty.
        See LICENSE.txt and NOTICE.txt.
        """);
    return 0;
}

// Numbers and capitals are read the same way on every PC.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
var phonemizer = new Phonemizer();
try
{
    while (input.ReadLine() is { } line)
    {
        var space = line.IndexOf(' ');
        output.WriteLine(space < 0 ? "" : phonemizer.Phonemize(line[..space], line[(space + 1)..]));
    }

    return 0;
}
catch (Exception e)
{
    // Ends here, so whoever waits for a line knows that none will come.
    Console.Error.WriteLine(e);
    return 1;
}
