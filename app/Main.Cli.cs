using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Trifle.Export;

namespace Trifle.App;

// Command-line export, for rendering without using the UI (e.g. under Xvfb on a Linux server, see linux/render.sh):
//   godot --path <Trifle> -- --export out.mp4 --midi song.mid [--audio song.wav] [--audio-offset 0]
//         [--project p.trifle | --preset visual.json] [--height 1080] [--fps 30] [--start 0] [--end 30]
//         [--encoder h264|h265] [--crf 18] [--x264-preset fast] [--ffmpeg ffmpeg] [--overwrite]
// Arguments go after "--" so Godot passes them through. --project loads a saved project
// (its MIDI, audio, score and look); --midi/--audio given as well replace the project's.
// Exit code 0 on success, 1 on any error.
public partial class Main
{
    private bool StartCliIfRequested()
    {
        string[] raw = OS.GetCmdlineUserArgs();
        if (Array.IndexOf(raw, "--export") < 0) return false;
        _ = RunCliExportAsync(raw);
        return true;
    }

    private static readonly string[] CliOptions =
    {
        "export", "midi", "audio", "audio-offset", "project", "preset", "height", "fps", "start", "end",
        "encoder", "crf", "x264-preset", "ffmpeg", "overwrite"
    };

    private static Dictionary<string, string> ParseCliArguments(string[] raw)
    {
        var result = new Dictionary<string, string>();
        for (int i = 0; i < raw.Length; i++)
        {
            if (!raw[i].StartsWith("--")) throw new ArgumentException("无法识别的参数：" + raw[i]);
            string key = raw[i][2..];
            if (Array.IndexOf(CliOptions, key) < 0) throw new ArgumentException("无法识别的参数：" + raw[i]);
            bool flag = key is "overwrite";
            result[key] = flag ? "1" : (i + 1 < raw.Length ? raw[++i] : throw new ArgumentException("参数缺少取值：--" + key));
        }
        return result;
    }

    private async Task RunCliExportAsync(string[] raw)
    {
        int code = 1;
        try
        {
            var args = ParseCliArguments(raw);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            static string Full(string path) => Path.GetFullPath(path);
            double Number(string key, double fallback) =>
                args.TryGetValue(key, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : fallback;

            if (args.TryGetValue("project", out var project) && !LoadProjectFile(Full(project)))
                throw new InvalidOperationException("载入项目失败：" + _status.Text);
            if (args.TryGetValue("midi", out var midi))
            {
                LoadMidiFile(Full(midi));
                if (_song == null || _song.Notes.Length == 0) throw new InvalidOperationException("载入 MIDI 失败：" + _status.Text);
            }
            if (_song == null || _song.Notes.Length == 0) throw new ArgumentException("请通过 --midi 或 --project 指定 MIDI。");
            if (args.TryGetValue("preset", out var preset) && !LoadVisualPreset(Full(preset)))
                throw new InvalidOperationException("载入视觉预设失败：" + _status.Text);
            if (args.TryGetValue("audio", out var audio) && !LoadAudioFile(Full(audio)))
                throw new InvalidOperationException("载入音频失败：" + _status.Text);
            if (args.ContainsKey("audio-offset")) SetAudioOffset(Number("audio-offset", 0));

            int height = (int)Number("height", 1080), fps = (int)Number("fps", 30);
            int width = height * 16 / 9 / 2 * 2;
            var encoding = new EncodingSettings
            {
                Encoder = args.GetValueOrDefault("encoder", "h264"),
                Crf = (int)Number("crf", 18),
                Preset = args.GetValueOrDefault("x264-preset", "fast"),
            };
            var settings = new ExportSettings(Full(args["export"]), Number("start", 0),
                Math.Min(Number("end", _playback.DurationSeconds), _playback.DurationSeconds),
                width, height, fps, args.ContainsKey("overwrite"), encoding);
            string ffmpeg = args.GetValueOrDefault("ffmpeg", FfmpegLocator.DefaultName);
            GD.Print($"[CLI] {settings.FrameCount} frames {width}x{height}@{fps} -> {settings.OutputPath}");

            var watch = System.Diagnostics.Stopwatch.StartNew();
            int lastPercent = -1;
            var progressTimer = new Timer { WaitTime = 5, Autostart = true };
            progressTimer.Timeout += () =>
            {
                var p = _exportProgress;
                int percent = p.TotalFrames > 0 ? p.Frames * 100 / p.TotalFrames : 0;
                if (percent != lastPercent)
                    GD.Print($"[CLI] {p.Stage} {p.Frames}/{p.TotalFrames} ({percent}%) {watch.Elapsed:hh\\:mm\\:ss}");
                lastPercent = percent;
            };
            AddChild(progressTimer);
            await ExportAsync(settings, ffmpeg);
            progressTimer.QueueFree();
            if (_exportProgress.Stage != "completed")
                throw new InvalidOperationException(_exportError.Length > 0 ? _exportError : "导出未完成：" + _exportProgress.Stage);
            GD.Print($"[CLI] done in {watch.Elapsed:hh\\:mm\\:ss}: {settings.OutputPath}");
            code = 0;
        }
        catch (Exception error)
        {
            GD.PrintErr("[CLI] " + error.Message);
        }
        GetTree().Quit(code);
    }
}
