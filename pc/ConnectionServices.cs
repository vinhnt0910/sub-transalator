using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Overlay;

namespace Ps5SubTranslator;

/// <summary>What the window's "Kết nối" tab uses: PS5 pairing and setting up the TV app.</summary>
/// <param name="Pairing">Pairs the app with the PS5 (Remote Play).</param>
/// <param name="TvDeploy">Installs the subtitle app on the TV and sends it the PC address.</param>
public sealed record ConnectionServices(Ps5PairingService Pairing, TvDeployService TvDeploy);
