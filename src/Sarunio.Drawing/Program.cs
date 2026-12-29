using System.Text;
using Sarunio.Drawing;

if (args is not [Protocol.Start])
{
    Console.WriteLine("This program draws the pictures of Sarunio. Sarunio starts it when it needs it.");
    return 1;
}

using var requests = new BinaryReader(new BufferedStream(Console.OpenStandardInput()), Encoding.UTF8);
using var answers = new BinaryWriter(new BufferedStream(Native.TakeOutput()), Encoding.UTF8);
Engine? engine = null;
try
{
    while (true)
    {
        var kind = (MessageKind)requests.ReadByte();
        var (folder, toolkit, card) = kind == MessageKind.Load ? (requests.ReadString(), requests.ReadString(), requests.ReadString()) : ("", "", "");
        var options = requests.ReadOptions();
        try
        {
            if (kind == MessageKind.Load)
            {
                engine = new Engine(folder, toolkit, card, options);
                answers.Write((byte)MessageKind.Loaded);
            }
            else
            {
                var picture = (engine ?? throw new DrawingException("No model was loaded.")).Draw(options, Report);
                answers.Write((byte)MessageKind.Drawn);
                answers.WritePicture(picture);
            }
        }
        catch (Exception e) when (e is DrawingException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            answers.Write((byte)MessageKind.Failed);
            answers.Write(e is DrawingException { IsOutOfMemory: true });
            answers.Write(e.Message);
        }

        answers.Flush();
    }
}
catch (Exception e) when (e is EndOfStreamException or IOException)
{
    // The app needs it no longer, or is gone.
    return 0;
}

void Report(double done)
{
    answers.Write((byte)MessageKind.Progress);
    answers.Write(done);
    answers.Flush();
}
