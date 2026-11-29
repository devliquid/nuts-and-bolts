"""All test definitions, built once."""
from . import cpu_tests, mem_tests, storage_tests

CPU = cpu_tests.build()
MEM = mem_tests.build()
STO = storage_tests.build()
ALL = CPU + MEM + STO


def by_id(test_id):
    return next(t for t in ALL if t.id == test_id)
