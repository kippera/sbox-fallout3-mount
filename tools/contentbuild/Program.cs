// Compiles the mount's content (its template materials) the way s&box's own mount build does (BuildMount.BuildContent):
// the shipped content worker does the compiling, driven through Sandbox.ContentBuild, with the engine's content mounted
// read-only. A material only gets the engine's "translucent" flag from a compiled .vmat_c, never from Material.Create.
//
// Usage: contentbuild <s&box dir> <worker launcher> <assets dir> <mod name>
// The launcher is a script that starts bin/managed/contentworker.dll, since s&box ships no native host for it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Sandbox.ContentBuild;

static class Program
{
	static int Main( string[] args )
	{
		if ( args.Length < 4 )
		{
			Console.Error.WriteLine( "Usage: contentbuild <s&box dir> <worker launcher> <assets dir> <mod name>" );
			return 2;
		}

		// Sandbox.ContentBuild and what it needs live in s&box's managed folder, not beside this program
		var managed = Path.Combine( Path.GetFullPath( args[0] ), "bin", "managed" );
		AssemblyLoadContext.Default.Resolving += ( context, name ) =>
		{
			var file = Path.Combine( managed, name.Name + ".dll" );
			return File.Exists( file ) ? context.LoadFromAssemblyPath( file ) : null;
		};

		return Build( Path.GetFullPath( args[0] ), Path.GetFullPath( args[1] ), Path.GetFullPath( args[2] ), args[3] );
	}

	// Kept apart from Main so the ContentBuild types are only resolved once the handler above is in place
	[MethodImpl( MethodImplOptions.NoInlining )]
	static int Build( string gameDir, string worker, string rootDir, string mod )
	{
		// Records and the built-in projects' compilers are only for this build, kept out of the shipped folder
		var temp = Directory.CreateTempSubdirectory( "sbox-mount" ).FullName;
		var compilers = Path.Combine( temp, "compilers" );
		Directory.CreateDirectory( compilers );

		ResourceCompiler compiler = null;
		try
		{
			if ( !Run( worker, $"-compileprojects \"{compilers}\"", gameDir ) ) return 1;

			var request = new BuildRequest
			{
				Roots = new[] { new ContentRoot( mod, rootDir, Path.Combine( temp, "state" ) ) },
				ReadOnlyMounts = ContentRoots.Engine( gameDir ).Select( x => (x.Mod, x.Path) ).ToArray(),
				OutputRoots = new Dictionary<string, string> { ["transient"] = rootDir },
				MaxJobs = ResourceCompiler.DefaultMaxJobs,
				Force = true,
			};

			compiler = new ResourceCompiler( worker, new AssetTypeTable( Path.Combine( gameDir, "bin", "assettypes.txt" ) ), request.Mounts, compilers );
			var report = ContentBuilder.Build( request, compiler, default );

			if ( !report.Success )
			{
				Console.Error.WriteLine( report.Error ?? report.Log.ToString() );
				foreach ( var error in report.Errors ) Console.Error.WriteLine( $"{error.Key}: {error.Value}" );
				Console.Error.WriteLine( $"Failed: {string.Join( ", ", report.Failed.Concat( report.Blocked ) )}" );
				return 1;
			}

			foreach ( var warning in report.Warnings ) Console.WriteLine( $"warning: {warning}" );
			Console.WriteLine( $"Content compiled: {report.Jobs.Count} compiled, {report.Unsupported.Count} unsupported" );
			return 0;
		}
		finally
		{
			compiler?.Finished();
			try { Directory.Delete( temp, true ); } catch ( IOException ) { }
		}
	}

	static bool Run( string file, string arguments, string workingDirectory )
	{
		var info = new ProcessStartInfo( file, arguments ) { WorkingDirectory = workingDirectory, UseShellExecute = false };
		using var process = Process.Start( info );
		process.WaitForExit();
		if ( process.ExitCode == 0 ) return true;

		Console.Error.WriteLine( $"{file} {arguments} exited with {process.ExitCode}" );
		return false;
	}
}
