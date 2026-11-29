using System.Drawing;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Capture;

/// <summary>Supplies pictures of the PS5 screen: the built-in Remote Play bridge or the chiaki-ng window.</summary>
public interface IFrameSource
{
  /// <summary>Raised with a short, user-facing status (connected, waiting for video, errors).</summary>
  event Action<string>? StatusChanged;

  /// <summary>True between <see cref="Start"/> and <see cref="Stop"/> (or until the bridge gave up reconnecting).</summary>
  bool IsStarted { get; }

  /// <summary>Prepares the source (connects to the PS5 for the bridge). Safe to call when already started.</summary>
  Task Start();

  /// <summary>Releases the source (disconnects from the PS5 for the bridge).</summary>
  Task Stop();

  /// <summary>Returns the part of the screen given by <paramref name="region"/> (fractions), or null when no picture is available yet.</summary>
  Task<Bitmap?> CaptureRegion(NormalizedRect region);
}
