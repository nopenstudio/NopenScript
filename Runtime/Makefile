CC ?= gcc
CFLAGS := -std=c11 -Wall -Wextra -Werror -O1 -g -fno-fast-math -ffp-contract=off -fsanitize=address,undefined -fno-omit-frame-pointer -Iinclude -Isrc
LDFLAGS := -fsanitize=address,undefined -lm -ldl -pthread

CORE_SRCS  := src/napp_loader.c src/napp_verifier.c src/napp_native.c src/napp_vm.c src/napp_disasm.c
CORE_HDRS  := src/napp_common.h src/napp_loader.h src/napp_verifier.h src/napp_native.h src/napp_elf_policy.h src/napp_vm.h src/napp_disasm.h include/nopen_native_context.h include/nopen_embed.h
EMBED_SRCS := $(CORE_SRCS) src/nopen_embed.c src/nopen_std_native.c
EMBED_HDRS := $(CORE_HDRS)

CLI_BIN    := build/nopen-runtime
RUNTIME_SO := build/libnopen_runtime.so
NATIVE_SO  := build/libnopen_std_native.so
ECHO_SO    := build/libnopen_test_echo.so
TEST_MVP   := build/test_mvp
TEST_EMBED := build/test_embed
# Sanitizer startup inserts ELF constructors. The provider code also runs in
# the instrumented embed library. Keep the ABI fixture DSOs constructor-free.
NATIVE_CFLAGS = $(filter-out -fsanitize=%,$(CFLAGS))
NATIVE_LDFLAGS = -nostartfiles -Wl,-z,relro,-z,now,-z,noexecstack

.PHONY: all clean test cli-smoke

all: $(CLI_BIN) $(RUNTIME_SO) $(NATIVE_SO) $(TEST_MVP) $(TEST_EMBED)

build:
	mkdir -p build

$(NATIVE_SO): src/nopen_std_native.c src/napp_native.h src/napp_common.h Makefile | build
	$(CC) $(NATIVE_CFLAGS) -fPIC -shared $(NATIVE_LDFLAGS) src/nopen_std_native.c -o $@

$(ECHO_SO): test/echo_native.c $(CORE_HDRS) Makefile | build
	$(CC) $(NATIVE_CFLAGS) -fPIC -shared $(NATIVE_LDFLAGS) test/echo_native.c -o $@

$(RUNTIME_SO): $(EMBED_SRCS) $(EMBED_HDRS) | build
	$(CC) $(CFLAGS) -fPIC -shared $(EMBED_SRCS) -o $@ $(LDFLAGS)

$(CLI_BIN): $(CORE_SRCS) src/main.c $(CORE_HDRS) | build
	$(CC) $(CFLAGS) $(CORE_SRCS) src/main.c -o $@ $(LDFLAGS)

$(TEST_MVP): $(CORE_SRCS) test/test_mvp.c $(CORE_HDRS) | build $(NATIVE_SO) $(ECHO_SO)
	$(CC) $(CFLAGS) $(CORE_SRCS) test/test_mvp.c -o $@ $(LDFLAGS)

$(TEST_EMBED): $(EMBED_SRCS) test/test_embed.c $(EMBED_HDRS) | build
	$(CC) $(CFLAGS) $(EMBED_SRCS) test/test_embed.c -o $@ $(LDFLAGS)

test: $(TEST_MVP) $(TEST_EMBED) $(CLI_BIN) $(RUNTIME_SO) $(NATIVE_SO)
	./$(TEST_MVP)
	./$(TEST_EMBED)

cli-smoke: $(CLI_BIN) $(NATIVE_SO)
	@echo "=== CLI: --version ==="
	./$(CLI_BIN) --version
	@echo "=== CLI: 01_arith_tut.app ==="
	./$(CLI_BIN) verify fixtures/01_arith_tut.app
	./$(CLI_BIN) run fixtures/01_arith_tut.app
	@echo "=== CLI: 02_branch_loop.app ==="
	./$(CLI_BIN) verify fixtures/02_branch_loop.app
	./$(CLI_BIN) run fixtures/02_branch_loop.app
	@echo "=== CLI: 03_call_static.app ==="
	./$(CLI_BIN) verify fixtures/03_call_static.app
	./$(CLI_BIN) run fixtures/03_call_static.app
	@echo "=== CLI: 04_unsupported_guard.app ==="
	./$(CLI_BIN) verify fixtures/04_unsupported_guard.app
	./$(CLI_BIN) run fixtures/04_unsupported_guard.app
	@echo "=== CLI: 05_dec_text.app ==="
	./$(CLI_BIN) verify fixtures/05_dec_text.app
	./$(CLI_BIN) run fixtures/05_dec_text.app
	@echo "=== CLI: 06_list_group.app ==="
	./$(CLI_BIN) verify fixtures/06_list_group.app
	./$(CLI_BIN) run fixtures/06_list_group.app
	@echo "=== CLI: 07_scope_block.app ==="
	./$(CLI_BIN) verify fixtures/07_scope_block.app
	./$(CLI_BIN) run fixtures/07_scope_block.app
	@echo "=== CLI: 08_select_child.app ==="
	./$(CLI_BIN) verify fixtures/08_select_child.app
	./$(CLI_BIN) run fixtures/08_select_child.app
	@echo "=== CLI: 09_repeat_child.app ==="
	./$(CLI_BIN) verify fixtures/09_repeat_child.app
	./$(CLI_BIN) run fixtures/09_repeat_child.app
	@echo "=== CLI: 10_block2_unsupported_guard.app ==="
	./$(CLI_BIN) verify fixtures/10_block2_unsupported_guard.app
	./$(CLI_BIN) run fixtures/10_block2_unsupported_guard.app
	@echo "=== CLI: 11_nbl_math.nbl + 11_nbl_caller.app ==="
	./$(CLI_BIN) verify fixtures/11_nbl_math.nbl
	./$(CLI_BIN) verify --lib fixtures/11_nbl_math.nbl fixtures/11_nbl_caller.app
	./$(CLI_BIN) run --lib fixtures/11_nbl_math.nbl fixtures/11_nbl_caller.app
	@echo "=== CLI: 12_gc_stress.app (64 KiB GC cap) ==="
	./$(CLI_BIN) verify fixtures/12_gc_stress.app
	./$(CLI_BIN) run --max-mem 65536 fixtures/12_gc_stress.app
	@echo "=== CLI: 13_block3_native_guard.app (default-DENY + allowlist) ==="
	./$(CLI_BIN) verify fixtures/13_block3_native_guard.app
	@./$(CLI_BIN) run fixtures/13_block3_native_guard.app; ec=$$?; echo "default_deny_exit_code=$$ec"; test $$ec -eq 12
	@SHA=$$(sha256sum $(NATIVE_SO) | awk '{print $$1}'); \
	  ./$(CLI_BIN) run --native demo=$(NATIVE_SO):$$SHA fixtures/13_block3_native_guard.app
	@echo "=== CLI: 14_e2e_session.app (.nbl + C native libnopen_std_native.so) ==="
	./$(CLI_BIN) verify --lib fixtures/11_nbl_math.nbl fixtures/14_e2e_session.app
	@SHA=$$(sha256sum $(NATIVE_SO) | awk '{print $$1}'); \
	  ./$(CLI_BIN) run --lib fixtures/11_nbl_math.nbl --native demo=$(NATIVE_SO):$$SHA --max-mem 1048576 --max-steps 100000 fixtures/14_e2e_session.app

clean:
	rm -rf build

build/elf-init.so: test/elf_fixture.c | build
	$(CC) $(NATIVE_CFLAGS) -DFIXTURE_INIT -shared -fPIC $(NATIVE_LDFLAGS) $< -o $@

build/elf-dependency.so: test/elf_fixture.c | build
	$(CC) $(NATIVE_CFLAGS) -shared -fPIC $(NATIVE_LDFLAGS) -Wl,-soname,elf-dependency.so $< -o $@

build/elf-needed.so: test/elf_fixture.c build/elf-dependency.so | build
	$(CC) $(NATIVE_CFLAGS) -shared -fPIC $(NATIVE_LDFLAGS) $< -Wl,--no-as-needed build/elf-dependency.so -o $@

build/elf-runpath.so: test/elf_fixture.c | build
	$(CC) $(NATIVE_CFLAGS) -shared -fPIC $(NATIVE_LDFLAGS) -Wl,-rpath,/invalid-fixture $< -o $@

build/test_elf_policy: test/test_elf_policy.c $(CORE_SRCS) $(CORE_HDRS) | build
	$(CC) $(CFLAGS) $< $(CORE_SRCS) -o $@ $(LDFLAGS) -Wl,--wrap=dlopen

.PHONY: test-elf-policy
test-elf-policy: build/test_elf_policy build/elf-init.so build/elf-needed.so build/elf-runpath.so $(ECHO_SO)
	./build/test_elf_policy
