CC ?= gcc
CFLAGS := -std=c11 -Wall -Wextra -Werror -O1 -g -fno-fast-math -ffp-contract=off -fsanitize=address,undefined -fno-omit-frame-pointer -Isrc
LDFLAGS := -fsanitize=address,undefined -lm

CORE_SRCS := src/napp_loader.c src/napp_verifier.c src/napp_vm.c src/napp_disasm.c
CLI_BIN   := build/napp_mvp
TEST_BIN  := build/test_mvp

.PHONY: all clean test cli-smoke

all: $(CLI_BIN) $(TEST_BIN)

build:
	mkdir -p build

$(CLI_BIN): $(CORE_SRCS) src/main.c src/napp_common.h src/napp_loader.h src/napp_verifier.h src/napp_vm.h src/napp_disasm.h | build
	$(CC) $(CFLAGS) $(CORE_SRCS) src/main.c -o $@ $(LDFLAGS)

$(TEST_BIN): $(CORE_SRCS) test/test_mvp.c src/napp_common.h src/napp_loader.h src/napp_verifier.h src/napp_vm.h src/napp_disasm.h | build
	$(CC) $(CFLAGS) $(CORE_SRCS) test/test_mvp.c -o $@ $(LDFLAGS)

test: $(TEST_BIN) $(CLI_BIN)
	./$(TEST_BIN)

cli-smoke: $(CLI_BIN)
	@echo "=== CLI: 01_arith_tut.app ==="
	./$(CLI_BIN) verify fixtures/01_arith_tut.app
	./$(CLI_BIN) run fixtures/01_arith_tut.app
	@echo "=== CLI: 02_branch_loop.app ==="
	./$(CLI_BIN) verify fixtures/02_branch_loop.app
	./$(CLI_BIN) run fixtures/02_branch_loop.app
	@echo "=== CLI: 03_call_static.app ==="
	./$(CLI_BIN) verify fixtures/03_call_static.app
	./$(CLI_BIN) run fixtures/03_call_static.app
	@echo "=== CLI: 04_unsupported_guard.app (promoted to Block 1 positive) ==="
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
	@echo "=== CLI: 10_block2_unsupported_guard.app (promoted to Block 2 capturing closure positive) ==="
	./$(CLI_BIN) verify fixtures/10_block2_unsupported_guard.app
	./$(CLI_BIN) run fixtures/10_block2_unsupported_guard.app
	@echo "=== CLI: 11_nbl_math.nbl + 11_nbl_caller.app ==="
	./$(CLI_BIN) verify fixtures/11_nbl_math.nbl
	./$(CLI_BIN) verify --lib fixtures/11_nbl_math.nbl fixtures/11_nbl_caller.app
	./$(CLI_BIN) run --lib fixtures/11_nbl_math.nbl fixtures/11_nbl_caller.app
	@echo "=== CLI: 12_gc_stress.app (64 KiB GC cap) ==="
	./$(CLI_BIN) verify fixtures/12_gc_stress.app
	./$(CLI_BIN) run --max-arena 65536 fixtures/12_gc_stress.app
	@echo "=== CLI: 13_block3_native_guard.app (expected exit 20 E_UNSUPPORTED_MVP) ==="
	./$(CLI_BIN) verify --abi-only fixtures/13_block3_native_guard.app
	@./$(CLI_BIN) run fixtures/13_block3_native_guard.app; ec=$$?; echo "exit_code=$$ec"; test $$ec -eq 20

clean:
	rm -rf build
