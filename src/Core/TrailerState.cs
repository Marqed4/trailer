// Lifecycle states of a camera session, used by TrailerController to gate input and restoring. Round phases.
namespace Trailer.Core
{
    // Entering/Snapshotting/Freezing are the setup steps; Exiting/Restoring are the teardown steps. Warmup
    // and gg.
    public enum TrailerState
    {
        Inactive,
        Entering,
        Snapshotting,
        Freezing,
        Active,
        Exiting,
        Restoring
    }
}
