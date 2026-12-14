`SymbolFixture.pdb` is a native x64 PDB built from `SymbolFixture.c`. The tests load the PDB directly through DbgHelp. The fixture DLL is only needed to inspect the RVAs when regenerating the PDB.

Run these commands from this directory in an x64 Visual Studio developer prompt.

```cmd
cl /nologo /c /Z7 /GS- /Od SymbolFixture.c
link /nologo /dll /noentry /nodefaultlib /debug:full /incremental:no /pdb:SymbolFixture.pdb SymbolFixture.obj
dumpbin /exports SymbolFixture.dll
```

After rebuilding, compare the export RVAs for `fixture_increment` and `fixture_value` with `FixtureFunctionRva` and `FixtureDataRva` in `DbgHelpSymbolReaderTests.cs`.
