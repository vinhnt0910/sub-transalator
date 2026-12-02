namespace Ps5SubTranslator.Translation;

/// <summary>What a live line's caller wants to hear about while and after it is translated.</summary>
/// <param name="Partial">The preferred provider's reply while it is being written (streaming), or null.</param>
/// <param name="Draft">The draft provider's whole translation when it comes first; it is shown at once.</param>
/// <param name="Refined">
/// The preferred provider's translation that arrived after the draft was kept, when it says something clearly different;
/// the caller may put it on screen if the line is still there. It is remembered either way.
/// </param>
public sealed record LineCallbacks(Action<string>? Partial = null, Action<string>? Draft = null, Action<string>? Refined = null);
