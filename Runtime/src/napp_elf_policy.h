#ifndef NAPP_ELF_POLICY_H
#define NAPP_ELF_POLICY_H

/* Included only by the Linux ELF loader. Read ELF structures by copy so
 * malformed alignment cannot cause an unaligned access. */
#include <elf.h>
#include <sys/mman.h>

#if UINTPTR_MAX == UINT64_MAX
typedef Elf64_Ehdr native_ehdr;
typedef Elf64_Phdr native_phdr;
typedef Elf64_Dyn native_dyn;
#define NATIVE_CLASS ELFCLASS64
#else
typedef Elf32_Ehdr native_ehdr;
typedef Elf32_Phdr native_phdr;
typedef Elf32_Dyn native_dyn;
#define NATIVE_CLASS ELFCLASS32
#endif

static bool native_extent(uint64_t off, uint64_t size, uint64_t limit)
{
    return off <= limit && size <= limit - off;
}

static bool native_machine(uint16_t machine)
{
#if defined(__x86_64__)
    return machine == EM_X86_64;
#elif defined(__i386__)
    return machine == EM_386;
#elif defined(__aarch64__)
    return machine == EM_AARCH64;
#elif defined(__arm__)
    return machine == EM_ARM;
#elif defined(__riscv)
    return machine == EM_RISCV;
#else
    (void)machine;
    return false;
#endif
}

static native_phdr native_ph(const uint8_t *image, const native_ehdr *header, uint32_t index)
{
    native_phdr ph;
    memcpy(&ph, image + header->e_phoff + index * sizeof(ph), sizeof(ph));
    return ph;
}

static bool native_syslib(const char *name)
{
    static const char *const libs[] = {
#ifdef __ANDROID__
        "libc.so", "libm.so", "libdl.so"
#else
        "libc.so.6", "libm.so.6", "libdl.so.2", "libpthread.so.0", "librt.so.1"
#endif
    };
    for (size_t i = 0; i < sizeof(libs) / sizeof(*libs); ++i)
        if (!strcmp(name, libs[i]))
            return true;
    return false;
}

static const uint8_t *native_elf_addr(const uint8_t *image, const native_ehdr *header,
                                      uint64_t address, uint64_t length)
{
    for (uint32_t i = 0; i < header->e_phnum; ++i) {
        native_phdr ph = native_ph(image, header, i);
        if (ph.p_type == PT_LOAD && address >= ph.p_vaddr &&
            native_extent(address - ph.p_vaddr, length, ph.p_filesz))
            return image + ph.p_offset + (address - ph.p_vaddr);
    }
    return NULL;
}

static const char *native_elf_precheck(const uint8_t *image, size_t size)
{
    native_ehdr header;
    const uint16_t endian = 1;
    const uint8_t encoding = *(const uint8_t *)&endian ? ELFDATA2LSB : ELFDATA2MSB;
    if (size < sizeof(header))
        return "truncated ELF header";
    memcpy(&header, image, sizeof(header));
    if (memcmp(header.e_ident, ELFMAG, SELFMAG) || header.e_ident[EI_CLASS] != NATIVE_CLASS ||
        header.e_ident[EI_DATA] != encoding || header.e_ident[EI_VERSION] != EV_CURRENT ||
        header.e_version != EV_CURRENT || header.e_type != ET_DYN || !native_machine(header.e_machine) ||
        header.e_ehsize != sizeof(header) || header.e_phentsize != sizeof(native_phdr) ||
        !header.e_phnum || header.e_phnum > 256 ||
        !native_extent(header.e_phoff, (uint64_t)header.e_phnum * sizeof(native_phdr), size))
        return "invalid ELF class, target or program header table";

    bool stack = false, relro = false;
    native_phdr dynamic = {0};
    for (uint32_t i = 0; i < header.e_phnum; ++i) {
        native_phdr ph = native_ph(image, &header, i);
        if (!native_extent(ph.p_offset, ph.p_filesz, size))
            return "ELF segment extends outside the file";
        switch (ph.p_type) {
        case PT_GNU_STACK:
            if (stack || (ph.p_flags & PF_X))
                return "PT_GNU_STACK executable or duplicated";
            stack = true;
            break;
        case PT_GNU_RELRO:
            if (relro || !ph.p_memsz)
                return "invalid PT_GNU_RELRO";
            relro = true;
            break;
        case PT_DYNAMIC:
            if (dynamic.p_type || !ph.p_filesz || ph.p_filesz % sizeof(native_dyn))
                return "invalid PT_DYNAMIC";
            dynamic = ph;
            break;
        case PT_LOAD:
            if (ph.p_filesz > ph.p_memsz || ph.p_memsz > UINT64_MAX - ph.p_vaddr ||
                ((ph.p_flags & (PF_W | PF_X)) == (PF_W | PF_X)))
                return "invalid or writable-executable PT_LOAD";
            break;
        case PT_INTERP:
            return "PT_INTERP is forbidden in native libraries";
        default:
            break;
        }
    }
    if (!stack || !relro)
        return "PT_GNU_STACK and PT_GNU_RELRO are mandatory";
    if (!dynamic.p_type ||
        native_elf_addr(image, &header, dynamic.p_vaddr, dynamic.p_filesz) != image + dynamic.p_offset)
        return "PT_DYNAMIC must belong to a file-backed PT_LOAD";

    const uint8_t *table = image + dynamic.p_offset;
    size_t entries = (size_t)dynamic.p_filesz / sizeof(native_dyn), used = 0;
    uint64_t strtab = 0, strsz = 0;
    bool now = false, terminated = false;
    for (; used < entries; ++used) {
        native_dyn item;
        memcpy(&item, table + used * sizeof(item), sizeof(item));
        if (item.d_tag == DT_NULL) {
            terminated = true;
            break;
        }
        switch (item.d_tag) {
        case DT_RPATH:
        case DT_RUNPATH:
            return "DT_RPATH/DT_RUNPATH is forbidden";
        case DT_INIT:
        case DT_INIT_ARRAY:
        case DT_PREINIT_ARRAY:
        case DT_FINI:
        case DT_FINI_ARRAY:
            return "DT_INIT/DT_INIT_ARRAY and other automatic hooks are forbidden";
        case DT_AUDIT:
        case DT_DEPAUDIT:
        case DT_FILTER:
        case DT_AUXILIARY:
        case DT_TEXTREL:
            return "automatic ELF audit/filter hooks and text relocations are forbidden";
        case DT_FLAGS:
            if (item.d_un.d_val & DF_TEXTREL)
                return "DF_TEXTREL is forbidden";
            now |= (item.d_un.d_val & DF_BIND_NOW) != 0;
            break;
        case DT_FLAGS_1:
            now |= (item.d_un.d_val & DF_1_NOW) != 0;
            break;
        case DT_STRTAB:
            if (strtab || !item.d_un.d_ptr)
                return "invalid or duplicate DT_STRTAB";
            strtab = item.d_un.d_ptr;
            break;
        case DT_STRSZ:
            if (strsz || !item.d_un.d_val)
                return "invalid or duplicate DT_STRSZ";
            strsz = item.d_un.d_val;
            break;
        default:
            break;
        }
    }
    if (!terminated || !now)
        return "terminated PT_DYNAMIC and DF_BIND_NOW or DF_1_NOW are mandatory";
    const uint8_t *strings = native_elf_addr(image, &header, strtab, strsz);
    if (!strings || !strtab || !strsz)
        return "invalid ELF dynamic string table";
    for (size_t i = 0; i < used; ++i) {
        native_dyn item;
        memcpy(&item, table + i * sizeof(item), sizeof(item));
        if (item.d_tag != DT_NEEDED)
            continue;
        uint64_t off = item.d_un.d_val;
        if (off >= strsz || !memchr(strings + off, 0, (size_t)(strsz - off)) ||
            !native_syslib((const char *)(strings + off)))
            return "DT_NEEDED outside the system library allowlist";
    }
    return NULL;
}
#endif
