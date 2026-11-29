namespace Ps5SubTranslator.Overlay;

/// <summary>What the phone remote page (http://&lt;pc&gt;:&lt;port&gt;/remote) can read and do.</summary>
public interface IRemoteControl
{
  /// <summary>Current state shown on the page.</summary>
  Task<RemoteStatus> GetStatus();

  /// <summary>Runs one of <see cref="RemoteCommands"/> and returns the new state.</summary>
  Task<RemoteStatus> Execute(string command);

  /// <summary>TV look settings with their options and current choices.</summary>
  Task<IReadOnlyList<RemoteSetting>> GetStyle();

  /// <summary>Picks option <paramref name="index"/> of setting <paramref name="key"/> and returns the settings again.</summary>
  Task<IReadOnlyList<RemoteSetting>> SetStyle(string key, int index);

  /// <summary>Colours of the selected game profile, so the page matches the window.</summary>
  Settings.UiTheme GetTheme();
}
