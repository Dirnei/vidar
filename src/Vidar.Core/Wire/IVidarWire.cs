namespace Vidar.Core.Wire;

/// <summary>
/// Marks a message that crosses between a plugin and the platform (directly, through the device
/// twin, or through publish-subscribe). Every such message has a versioned name in
/// <see cref="WireManifests"/> and travels through <see cref="VidarWireSerializer"/>. See
/// docs/plugin-wire-contract.md before changing one.
/// </summary>
public interface IVidarWire;
