using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Sarunio.Core;

namespace Sarunio.Backends.AudioCpp;

/// <summary>The few calls of audio.cpp's C interface (include/audiocpp.h, ABI 0.x) that speaking and listening need.</summary>
internal static partial class AudioLibrary
{
    public const int Ok = 0;

    private const string Library = "audiocpp";
    private const string FileName = "audiocpp.dll";
    private const uint AbiMajor = 0;
    private const int WarnLevel = 3;

    private static readonly Lock LoadLock = new();
    private static nint _handle;

    static AudioLibrary() => NativeLibrary.SetDllImportResolver(typeof(AudioLibrary).Assembly, (name, _, _) => name == Library ? _handle : 0);

    /// <summary>The optional part of the app that brings the library, by its name on the Settings screen.</summary>
    public const string PartName = "Engine for more voices";

    public static string? FindLibrary() => AppFolders.ListTools("audio.cpp").Append(AppContext.BaseDirectory)
        .Select(folder => Path.Combine(folder, FileName)).FirstOrDefault(File.Exists);

    /// <summary>Loads the library once; it stays for as long as the app runs.</summary>
    /// <exception cref="EngineException">It is missing or of another version.</exception>
    public static void EnsureLoaded()
    {
        lock (LoadLock)
        {
            var isNew = _handle == 0;
            if (isNew)
            {
                var path = FindLibrary() ?? throw new EngineException($"This model needs an engine that is not installed. Add \"{PartName}\" on the Settings screen.") { IsMissingPart = true };
                try
                {
                    _handle = NativeLibrary.Load(path);
                }
                catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
                {
                    throw new EngineException($"The part \"{PartName}\" could not be loaded. Remove it on the Settings screen and add it again.", e) { IsMissingPart = true };
                }
            }

            // Each time, because a wrong one stays loaded.
            if (AbiVersion() >> 16 != AbiMajor)
            {
                throw new EngineException($"The part \"{PartName}\" has version {AbiVersion() >> 16}.{(AbiVersion() >> 8) & 0xff}, which this app does not know.") { IsMissingPart = true };
            }

            if (!isNew)
            {
                return;
            }

            // Otherwise every sentence writes its timings to the console.
            unsafe
            {
                LogSet(&OnLog, 0);
            }
        }
    }

    /// <exception cref="EngineException">With audio.cpp's own explanation.</exception>
    public static void Check(int status, string what)
    {
        if (status != Ok)
        {
            throw new EngineException($"{what} ({Marshal.PtrToStringUTF8(LastError())})");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(int level, nint text, nint userData)
    {
        if (level >= WarnLevel)
        {
            DebugLog.Write("Audio engine", "audio.cpp: " + Marshal.PtrToStringUTF8(text)?.Trim());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ModelConfig
    {
        public nint Family;
        public nint ConfigId;
        public nint WeightId;
        public nint SpecOverride;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BackendConfig
    {
        public nint Backend;
        public int Device;
        public int Threads;
    }

    [LibraryImport(Library, EntryPoint = "audiocpp_abi_version")]
    public static partial uint AbiVersion();

    [LibraryImport(Library, EntryPoint = "audiocpp_last_error")]
    private static partial nint LastError();

    [LibraryImport(Library, EntryPoint = "audiocpp_log_set")]
    private static unsafe partial void LogSet(delegate* unmanaged[Cdecl]<int, nint, nint, void> callback, nint userData);

    [LibraryImport(Library, EntryPoint = "audiocpp_registry_create", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int RegistryCreate(string? configPath, out nint registry);

    [LibraryImport(Library, EntryPoint = "audiocpp_registry_free")]
    public static partial void RegistryFree(nint registry);

    [LibraryImport(Library, EntryPoint = "audiocpp_model_load", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ModelLoad(nint registry, string path, in ModelConfig config, nint options, out nint model);

    [LibraryImport(Library, EntryPoint = "audiocpp_model_free")]
    public static partial void ModelFree(nint model);

    [LibraryImport(Library, EntryPoint = "audiocpp_session_create", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SessionCreate(nint model, string task, string mode, in BackendConfig backend, nint options, out nint session);

    [LibraryImport(Library, EntryPoint = "audiocpp_session_free")]
    public static partial void SessionFree(nint session);

    [LibraryImport(Library, EntryPoint = "audiocpp_session_run")]
    public static partial int SessionRun(nint session, nint request, out nint result);

    [LibraryImport(Library, EntryPoint = "audiocpp_request_create")]
    public static partial nint RequestCreate();

    [LibraryImport(Library, EntryPoint = "audiocpp_request_free")]
    public static partial void RequestFree(nint request);

    [LibraryImport(Library, EntryPoint = "audiocpp_request_set_text", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int RequestSetText(nint request, string text, string? language);

    /// <summary>The language alone. The call above also sets the option "language", which some models refuse.</summary>
    [LibraryImport(Library, EntryPoint = "audiocpp_request_set_text_language", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int RequestSetTextLanguage(nint request, string language);

    [LibraryImport(Library, EntryPoint = "audiocpp_request_set_audio")]
    public static unsafe partial int RequestSetAudio(nint request, float* samples, nuint frames, int sampleRate, int channels);

    [LibraryImport(Library, EntryPoint = "audiocpp_model_supports", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ModelSupports(nint model, string task, string mode);

    [LibraryImport(Library, EntryPoint = "audiocpp_request_set_option", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int RequestSetOption(nint request, string key, string value);

    [LibraryImport(Library, EntryPoint = "audiocpp_request_set_voice_audio")]
    public static unsafe partial int RequestSetVoiceAudio(nint request, float* samples, nuint frames, int sampleRate, int channels);

    [LibraryImport(Library, EntryPoint = "audiocpp_options_create")]
    public static partial nint OptionsCreate();

    [LibraryImport(Library, EntryPoint = "audiocpp_options_set", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int OptionsSet(nint options, string key, string value);

    [LibraryImport(Library, EntryPoint = "audiocpp_options_free")]
    public static partial void OptionsFree(nint options);

    [LibraryImport(Library, EntryPoint = "audiocpp_result_audio")]
    public static partial int ResultAudio(nint result, out nint samples, out nuint frames, out int sampleRate, out int channels);

    [LibraryImport(Library, EntryPoint = "audiocpp_result_text")]
    public static partial int ResultText(nint result, out nint text, out nint language);

    [LibraryImport(Library, EntryPoint = "audiocpp_result_free")]
    public static partial void ResultFree(nint result);
}
