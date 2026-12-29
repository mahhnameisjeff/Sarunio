using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sarunio.Drawing;

/// <summary>
/// The part of the C interface of stable-diffusion.cpp that is needed here, as in include/stable-diffusion.h of the release
/// named in starter/starter-models.json. Check it against that file when the release changes.
/// </summary>
internal static unsafe partial class Native
{
    private const string Library = "stable-diffusion";

    public const int Ok = 0;
    public const int OutOfMemory = 6;

    /// <summary>SD_TENSOR_U8: pictures have a byte for each colour.</summary>
    public const int Bytes = 1;

    /// <summary>SD_LOG_WARN; errors are above it.</summary>
    public const int Warning = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct GenerationProgress
    {
        public byte* Stage;
        public byte* Detail;
        public byte* Unit;
        public long Completed;
        public long Total;
        public void* StageData;
    }

    /// <summary>sd_lora_t.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Lora
    {
        /// <summary>Only for models that draw with two halves, which make films.</summary>
        public byte IsHighNoise;
        public float Strength;
        public byte* Path;
    }

    /// <summary>The beginning of sd_sampling_progress_t, which is all that is read.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SamplingProgress
    {
        public int Pass;
    }

    /// <summary>
    /// Takes the output of this program for its answers alone. What the library writes there goes to the error output from now
    /// on, so it cannot end up between them. Call it before the library is loaded.
    /// </summary>
    public static FileStream TakeOutput()
    {
        const int output = 1, errors = 2;
        var own = _dup(output);
        if (own < 0 || _dup2(errors, output) != 0)
        {
            throw new IOException("The output of this program is not connected.");
        }

        return new FileStream(new SafeFileHandle(_get_osfhandle(own), ownsHandle: false), FileAccess.Write);
    }

    /// <summary>Loads the library and those it needs from its own folder.</summary>
    /// <param name="toolkit">Another folder for those that are not there; may be empty.</param>
    /// <exception cref="DllNotFoundException">It is missing or damaged.</exception>
    public static void Load(string folder, string toolkit)
    {
        var places = DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32;
        if (toolkit.Length > 0)
        {
            places |= AddDllDirectory(toolkit) != 0 ? DllImportSearchPath.UserDirectories : throw new DllNotFoundException($"{toolkit} cannot be used.");
        }

        var library = NativeLibrary.Load(Path.Combine(folder, Library + ".dll"), typeof(Native).Assembly, places);
        NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, (string name, Assembly _, DllImportSearchPath? _) => name == Library ? library : 0);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint AddDllDirectory(string folder);

    /// <summary>The C runtime of Windows, which the library shares with this program.</summary>
    private const string Runtime = "ucrtbase.dll";

    [LibraryImport(Runtime)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int _dup(int file);

    [LibraryImport(Runtime)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int _dup2(int from, int to);

    [LibraryImport(Runtime)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint _get_osfhandle(int file);

    [LibraryImport(Library)]
    public static partial byte* sd_get_last_error();

    [LibraryImport(Library)]
    public static partial nuint sd_list_devices(byte* buffer, nuint size);

    [LibraryImport(Library)]
    public static partial nint sd_ctx_opt_create();

    [LibraryImport(Library)]
    public static partial nint sd_img_gen_opt_create();

    [LibraryImport(Library)]
    public static partial void sd_opt_free(nint options);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_bool(nint options, string key, [MarshalAs(UnmanagedType.U1)] bool value);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_int(nint options, string key, long value);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_float(nint options, string key, double value);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_string(nint options, string key, string value);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_tensor(nint options, string key, nint tensor);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_tensors(nint options, string key, nint* tensors, nuint count);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_floats(nint options, string key, float* values, nuint count);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sd_opt_set_loras(nint options, string key, Lora* values, nuint count);

    [LibraryImport(Library)]
    public static partial nint sd_tensor_create(int type, nuint rank, long* shape, void* data, nuint size);

    [LibraryImport(Library)]
    public static partial void sd_tensor_free(nint tensor);

    [LibraryImport(Library)]
    public static partial int sd_tensor_type(nint tensor);

    [LibraryImport(Library)]
    public static partial nuint sd_tensor_rank(nint tensor);

    [LibraryImport(Library)]
    public static partial long sd_tensor_dim(nint tensor, nuint axis);

    [LibraryImport(Library)]
    public static partial nuint sd_tensor_byte_size(nint tensor);

    [LibraryImport(Library)]
    public static partial void* sd_tensor_data(nint tensor);

    [LibraryImport(Library)]
    public static partial int sd_ctx_create(nint options, out nint context);

    [LibraryImport(Library)]
    public static partial void sd_ctx_free(nint context);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool sd_ctx_supports_image_generation(nint context);

    [LibraryImport(Library)]
    public static partial int sd_ctx_set_progress_callback(nint context, delegate* unmanaged[Cdecl]<GenerationProgress*, void*, void> callback, void* data, void* options);

    [LibraryImport(Library)]
    public static partial int sd_generate_image(nint context, nint options, out nint result);

    [LibraryImport(Library)]
    public static partial nint sd_result_get_image(nint result, nuint index);

    [LibraryImport(Library)]
    public static partial void sd_result_free(nint result);

    [LibraryImport(Library)]
    public static partial void sd_set_log_callback(delegate* unmanaged[Cdecl]<int, byte*, void*, void> callback, void* data, [MarshalAs(UnmanagedType.U1)] bool useOutputThread);
}
