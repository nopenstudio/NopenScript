CC ?= gcc
CFLAGS := -std=c11 -Wall -Wextra -Werror -O1 -g -fsanitize=address,undefined -fno-omit-frame-pointer -Isrc
LDFLAGS := -fsanitize=address,undefined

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
	@echo "=== CLI: 04_unsupported_guard.app (expected exit 20 E_UNSUPPORTED_MVP) ==="
	./$(CLI_BIN) verify --abi-only fixtures/04_unsupported_guard.app
	@./$(CLI_BIN) run fixtures/04_unsupported_guard.app; ec=$$?; echo "exit_code=$$ec"; test $$ec -eq 20

clean:
	rm -rf build
