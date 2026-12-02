namespace SlimCs.Tests;

// Collections that run alone (after the parallel tests): their tests read or change process-wide state, which a test
// running beside them would see or disturb.

/// <summary>Tests that count process-wide state (ScriptRelays.Factories): any other test may add to it.</summary>
[CollectionDefinition("serial", DisableParallelization = true)]
public class SerialCollection { }

/// <summary>Tests that switch SlimBindings.UseGeneratedWrappers off for a while: every compile meanwhile would see it.</summary>
[CollectionDefinition("bindings", DisableParallelization = true)]
public class BindingsCollection { }
