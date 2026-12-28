/* Inert fixture. It exports a value and optionally marks local state. */
#ifdef FIXTURE_INIT
static volatile unsigned observed;
__attribute__((constructor))
static void fixture_init(void)
{
    observed = 1;
}
#endif

int fixture_value(void)
{
    return 1;
}
