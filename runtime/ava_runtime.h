/* What C code that hosts Ava code, or is called by it, may use. */
#ifndef AVA_RUNTIME_H
#define AVA_RUNTIME_H

#include <stdbool.h>

/* A garbage-collected object. Any collection may move it, so C code must not keep a pointer to
 * one across a call into Ava or into this header, except through a handle. */
struct ava_object;

/* Every thread registers before it runs Ava code, and unregisters before it exits. The thread that
 * runs an Ava program's Main is registered already. */
void ava_thread_register(void);
void ava_thread_unregister(void);

/* A registered thread may call Ava functions and touch objects only between enter and leave.
 * Collections wait for entered threads to reach a safepoint, so leave before blocking.
 *
 * Function pointers that Ava code passed to C need neither, because they enter and leave as needed. The
 * thread that calls one must be registered. */
void ava_thread_enter(void);
void ava_thread_leave(void);

/* Keeps an object alive and tracks it as it moves. A pinned object does not move until the handle
 * is freed, so pointers into it stay valid. Pins make collection less efficient; keep them short. */
struct ava_handle;
struct ava_handle *ava_handle_create(struct ava_object *object, bool pinned);
struct ava_object *ava_handle_get(const struct ava_handle *handle);
void ava_handle_free(struct ava_handle *handle);

/* The first field of an object or the first element of an array. Null for null. */
void *ava_object_contents(struct ava_object *object);

#endif
