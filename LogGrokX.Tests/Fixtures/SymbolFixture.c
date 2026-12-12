#line 1 "SymbolFixture.c"
__declspec(dllexport) int fixture_value = 5;

__declspec(dllexport) int fixture_increment(int value)
{
    return value + 1;
}
