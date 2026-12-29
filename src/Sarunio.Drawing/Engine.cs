using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Sarunio.Drawing;

/// <summary>The library could not do what was asked.</summary>
internal sealed class DrawingException(string message, bool isOutOfMemory = false) : Exception(message)
{
    public bool IsOutOfMemory => isOutOfMemory;
}

/// <summary>One image model in stable-diffusion.cpp. Not for use in parallel.</summary>
internal sealed unsafe class Engine : IDisposable
{
    /// <summary>What drawing itself takes; the rest is reading the words, and turning the result into a picture.</summary>
    private const double StepsFrom = 0.05;
    private const double StepsTo = 0.9;

    private static readonly List<string> Warnings = [];
    private static Action<double>? _report;
    private static int _passes;

    private nint _context;

    /// <param name="folder">Where the library is.</param>
    /// <param name="toolkit">Where the libraries of AMD's toolkit are; empty for an engine that does not need them.</param>
    /// <param name="card">The name of the card to use with the toolkit; empty leaves the choice to the library.</param>
    public Engine(string folder, string toolkit, string card, IReadOnlyDictionary<string, object> options)
    {
        Native.Load(folder, toolkit);
        Native.sd_set_log_callback(&OnLog, null, false);
        if (card.Length > 0)
        {
            // Without a card that it can use, the library would draw on the processor, which takes many minutes, and say nothing.
            options = new Dictionary<string, object>(options)
            {
                ["backend"] = Protocol.FindRocmDevice(ListDevices(), card) ?? throw new DrawingException($"AMD's toolkit does not find {card}."),
            };
        }

        var native = Native.sd_ctx_opt_create();
        try
        {
            Set(native, options);
            Check(Native.sd_ctx_create(native, out _context));
        }
        finally
        {
            Native.sd_opt_free(native);
        }

        // It has not looked at the files until now.
        if (!Native.sd_ctx_supports_image_generation(_context))
        {
            throw Failure(false);
        }

        // Without a callback it writes a progress bar to the terminal, which is not there.
        Check(Native.sd_ctx_set_progress_callback(_context, &OnProgress, null, null));
    }

    private static string ListDevices()
    {
        var bytes = new byte[Native.sd_list_devices(null, 0) + 1];
        fixed (byte* first = bytes)
        {
            Native.sd_list_devices(first, (nuint)bytes.Length);
            return Marshal.PtrToStringUTF8((nint)first) ?? "";
        }
    }

    public Picture Draw(IReadOnlyDictionary<string, object> options, Action<double> report)
    {
        lock (Warnings)
        {
            Warnings.Clear();
        }

        (_report, _passes) = (report, options.TryGetValue("hires.enabled", out var again) && again is true ? 2 : 1);
        var native = Native.sd_img_gen_opt_create();
        nint result = 0;
        try
        {
            Set(native, options);
            Check(Native.sd_generate_image(_context, native, out result));
            return Read(Native.sd_result_get_image(result, 0));
        }
        finally
        {
            Native.sd_result_free(result);
            Native.sd_opt_free(native);
            _report = null;
        }
    }

    public void Dispose()
    {
        Native.sd_ctx_free(_context);
        _context = 0;
    }

    private static void Set(nint native, IReadOnlyDictionary<string, object> options)
    {
        foreach (var (name, value) in options)
        {
            Check(value switch
            {
                string text => Native.sd_opt_set_string(native, name, text),
                long whole => Native.sd_opt_set_int(native, name, whole),
                double number => Native.sd_opt_set_float(native, name, number),
                bool yes => Native.sd_opt_set_bool(native, name, yes),
                Picture picture => SetPictures(native, name, [picture], isList: false),
                IReadOnlyList<Picture> pictures => SetPictures(native, name, pictures, isList: true),
                IReadOnlyList<AddOn> addOns => SetAddOns(native, name, addOns),
                IReadOnlyList<double> numbers => SetNumbers(native, name, numbers),
                _ => throw new DrawingException($"The option '{name}' cannot be set."),
            }, name);
        }
    }

    private static int SetNumbers(nint native, string name, IReadOnlyList<double> numbers)
    {
        fixed (float* first = numbers.Select(n => (float)n).ToArray())
        {
            return Native.sd_opt_set_floats(native, name, first, (nuint)numbers.Count);
        }
    }

    private static int SetAddOns(nint native, string name, IReadOnlyList<AddOn> addOns)
    {
        var values = new Native.Lora[addOns.Count];
        try
        {
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = new Native.Lora { Strength = (float)addOns[i].Strength, Path = (byte*)Marshal.StringToCoTaskMemUTF8(addOns[i].Path) };
            }

            fixed (Native.Lora* first = values)
            {
                return Native.sd_opt_set_loras(native, name, first, (nuint)values.Length);
            }
        }
        finally
        {
            // The options keep a copy of each path.
            foreach (var value in values)
            {
                Marshal.FreeCoTaskMem((nint)value.Path);
            }
        }
    }

    private static int SetPictures(nint native, string name, IReadOnlyList<Picture> pictures, bool isList)
    {
        var tensors = new nint[pictures.Count];
        var shape = stackalloc long[3];
        try
        {
            for (var i = 0; i < tensors.Length; i++)
            {
                (shape[0], shape[1], shape[2]) = (3, pictures[i].Width, pictures[i].Height);
                fixed (byte* pixels = pictures[i].Pixels)
                {
                    tensors[i] = Native.sd_tensor_create(Native.Bytes, 3, shape, pixels, (nuint)pictures[i].Pixels.Length);
                }

                if (tensors[i] == 0)
                {
                    throw Failure(false);
                }
            }

            fixed (nint* first = tensors)
            {
                return isList ? Native.sd_opt_set_tensors(native, name, first, (nuint)tensors.Length) : Native.sd_opt_set_tensor(native, name, tensors[0]);
            }
        }
        finally
        {
            // The options keep what they need.
            foreach (var tensor in tensors)
            {
                Native.sd_tensor_free(tensor);
            }
        }
    }

    private static Picture Read(nint image)
    {
        var colours = image == 0 || Native.sd_tensor_type(image) != Native.Bytes || Native.sd_tensor_rank(image) != 3 ? 0 : Native.sd_tensor_dim(image, 0);
        if (colours is not (3 or 4))
        {
            throw new DrawingException("The engine gave back something that is not a picture.");
        }

        var (width, height) = ((int)Native.sd_tensor_dim(image, 1), (int)Native.sd_tensor_dim(image, 2));
        var pixels = new ReadOnlySpan<byte>(Native.sd_tensor_data(image), checked((int)Native.sd_tensor_byte_size(image)));
        return new Picture(width, height, colours == 4 ? Picture.OnWhite(pixels) : pixels.ToArray());
    }

    /// <param name="option">The option that was being set, if any.</param>
    private static void Check(int status, string? option = null)
    {
        if (status != Native.Ok)
        {
            throw Failure(status == Native.OutOfMemory, option);
        }
    }

    private static DrawingException Failure(bool isOutOfMemory, string? option = null)
    {
        var reason = Marshal.PtrToStringUTF8((nint)Native.sd_get_last_error()) ?? "";
        lock (Warnings)
        {
            // Memory of the graphics card can run out in a part of the library that has no word for it.
            isOutOfMemory |= Warnings.Append(reason).Any(Protocol.IsAboutMemory);
            reason = reason.Length > 0 ? reason : Warnings.LastOrDefault() ?? "";
        }

        return new DrawingException(option is null ? reason : $"{option}: {reason}", isOutOfMemory);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(int level, byte* text, void* data)
    {
        if (level < Native.Warning || Marshal.PtrToStringUTF8((nint)text)?.Trim() is not { Length: > 0 } line)
        {
            return;
        }

        // Several threads of the library may report at the same time.
        lock (Warnings)
        {
            if (Warnings.Count < 200)
            {
                Warnings.Add(line);
            }
        }

        Console.Error.WriteLine(line);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnProgress(Native.GenerationProgress* progress, void* data)
    {
        if (progress->Total <= 0 || progress->StageData is null || !MemoryMarshal.CreateReadOnlySpanFromNullTerminated(progress->Stage).SequenceEqual("sampling"u8))
        {
            return;
        }

        try
        {
            var pass = Math.Clamp(((Native.SamplingProgress*)progress->StageData)->Pass, 1, _passes);
            _report?.Invoke(StepsFrom + ((StepsTo - StepsFrom) * (pass - 1 + ((double)progress->Completed / progress->Total)) / _passes));
        }
        catch (IOException)
        {
            // The app is gone, and this program will be in a moment. Nothing may be thrown into the library.
        }
    }
}
