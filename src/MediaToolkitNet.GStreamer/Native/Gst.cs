#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer.Native;

/// <summary>
/// The GStreamer, GObject and GLib entry points this backend uses.
/// </summary>
/// <remarks>
/// <para>
/// Everything is resolved once out of the shared libraries and called through
/// an unmanaged function pointer, the same way the FFmpeg binding works. No
/// varargs function is bound: <c>g_object_set</c> cannot be called safely
/// through a fixed signature, so element properties go through
/// <c>gst_util_set_object_arg</c>, which takes the value as a string and lets
/// GObject convert it.
/// </para>
/// <para>
/// GStreamer keeps a stable ABI across the whole 1.x series, so the few struct
/// offsets this backend needs live in <see cref="GstLayout"/> and are confirmed
/// at startup rather than trusted.
/// </para>
/// </remarks>
public static unsafe class Gst
{
    private static readonly Lock Gate = new();
    private static bool _initialised;
    private static Exception? _failure;

    /// <summary>libgstreamer-1.0, once loaded.</summary>
    public static NativeModule Core { get; private set; } = null!;

    /// <summary>libgstapp-1.0, which carries appsrc and appsink.</summary>
    public static NativeModule App { get; private set; } = null!;

    /// <summary>libgobject-2.0.</summary>
    public static NativeModule GObject { get; private set; } = null!;

    /// <summary>libglib-2.0.</summary>
    public static NativeModule GLib { get; private set; } = null!;

    /// <summary>The version GStreamer reports, once it has been initialised.</summary>
    public static string? VersionString { get; private set; }

    /// <summary>True once GStreamer loaded, initialised and passed the layout checks.</summary>
    public static bool IsAvailable
    {
        get
        {
            TryInitialise();
            return _failure is null;
        }
    }

    /// <summary>Loads and initialises GStreamer, throwing when it is not usable.</summary>
    /// <exception cref="MediaBackendUnavailableException">GStreamer is missing or unusable.</exception>
    public static void EnsureLoaded()
    {
        TryInitialise();
        if (_failure is not null)
        {
            throw _failure as MediaBackendUnavailableException
                  ?? new MediaBackendUnavailableException(
                      GstConstants.BackendName, $"could not initialise GStreamer: {_failure.Message}", _failure);
        }
    }

    // ------------------------------------------------------------------ glib

    /// <summary><c>void g_free(gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> g_free;

    /// <summary><c>GList *g_list_append(GList *, gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void*> g_list_append;

    /// <summary><c>void g_list_free(GList *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> g_list_free;

    /// <summary><c>GQuark g_quark_from_string(const gchar *)</c>, which copies the string.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint> g_quark_from_string;

    /// <summary><c>GError *g_error_new_literal(GQuark, gint, const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<uint, int, byte*, void*> g_error_new_literal;

    /// <summary><c>void g_error_free(GError *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> g_error_free;

    // --------------------------------------------------------------- gobject

    /// <summary><c>void g_object_unref(gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> g_object_unref;

    /// <summary><c>GParamSpec *g_object_class_find_property(GObjectClass *, const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*> g_object_class_find_property;

    /// <summary><c>gboolean g_type_check_instance_is_a(GTypeInstance *, GType)</c>, behind the G_TYPE_CHECK macros.</summary>
    public static delegate* unmanaged[Cdecl]<void*, nuint, int> g_type_check_instance_is_a;

    /// <summary><c>GValue *g_value_init(GValue *, GType)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, nuint, byte*> g_value_init;

    /// <summary><c>void g_value_set_string(GValue *, const gchar *)</c>, which copies the string.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, byte*, void> g_value_set_string;

    /// <summary><c>void g_value_unset(GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, void> g_value_unset;

    // ------------------------------------------------------------- gstreamer

    /// <summary><c>gboolean gst_init_check(int *argc, char **argv[], GError **)</c></summary>
    public static delegate* unmanaged[Cdecl]<int*, byte***, void**, int> gst_init_check;

    /// <summary><c>gchar *gst_version_string(void)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<byte*> gst_version_string;

    /// <summary><c>GstElement *gst_parse_launch(const gchar *, GError **)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, void**, void*> gst_parse_launch;

    /// <summary><c>GstElement *gst_parse_launch_full(const gchar *, GstParseContext *, GstParseFlags, GError **)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*, int, void**, void*> gst_parse_launch_full;

    /// <summary><c>gchar *gst_filename_to_uri(const gchar *, GError **)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void**, byte*> gst_filename_to_uri;

    /// <summary><c>GstElement *gst_element_factory_make(const gchar *factory, const gchar *name)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, byte*, void*> gst_element_factory_make;

    /// <summary><c>GstStateChangeReturn gst_element_set_state(GstElement *, GstState)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int, int> gst_element_set_state;

    /// <summary><c>GstStateChangeReturn gst_element_get_state(GstElement *, GstState *, GstState *, GstClockTime)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, int*, ulong, int> gst_element_get_state;

    /// <summary><c>gboolean gst_element_query_duration(GstElement *, GstFormat, gint64 *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int, long*, int> gst_element_query_duration;

    /// <summary><c>gboolean gst_element_query_position(GstElement *, GstFormat, gint64 *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int, long*, int> gst_element_query_position;

    /// <summary><c>gboolean gst_element_seek_simple(GstElement *, GstFormat, GstSeekFlags, gint64)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int, int, long, int> gst_element_seek_simple;

    /// <summary><c>GstBus *gst_element_get_bus(GstElement *)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_element_get_bus;

    /// <summary><c>GstElement *gst_bin_get_by_name(GstBin *, const gchar *)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*> gst_bin_get_by_name;

    /// <summary><c>gchar *gst_object_get_name(GstObject *)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_object_get_name;

    /// <summary><c>GstElement *gst_pipeline_new(const gchar *name)</c>, with a floating reference.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> gst_pipeline_new;

    /// <summary><c>gboolean gst_bin_add(GstBin *, GstElement *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_bin_add;

    /// <summary><c>gboolean gst_element_link_pads(GstElement *, const gchar *, GstElement *, const gchar *)</c>; a null name lets GStreamer pick.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*, byte*, int> gst_element_link_pads;

    /// <summary><c>gboolean gst_bin_remove(GstBin *, GstElement *)</c>, which unlinks the element and drops the bin's reference.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_bin_remove;

    /// <summary><c>void gst_element_unlink(GstElement *, GstElement *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void> gst_element_unlink;

    /// <summary><c>gboolean gst_object_set_name(GstObject *, const gchar *)</c>, only before the object has a parent.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, int> gst_object_set_name;

    /// <summary><c>GstStructure *gst_structure_from_string(const gchar *, gchar **end)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, byte**, void*> gst_structure_from_string;

    /// <summary><c>void gst_structure_free(GstStructure *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> gst_structure_free;

    /// <summary><c>gint gst_structure_n_fields(const GstStructure *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_structure_n_fields;

    /// <summary><c>const gchar *gst_structure_nth_field_name(const GstStructure *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint, byte*> gst_structure_nth_field_name;

    /// <summary><c>const GValue *gst_structure_get_value(const GstStructure *, const gchar *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*> gst_structure_get_value;

    /// <summary><c>GType gst_structure_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_structure_get_type;

    /// <summary><c>guint gst_caps_get_size(const GstCaps *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint> gst_caps_get_size;

    /// <summary><c>GType gst_caps_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_caps_get_type;

    /// <summary><c>GType gst_fraction_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_fraction_get_type;

    /// <summary><c>GType gst_value_list_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_value_list_get_type;

    /// <summary><c>GType gst_value_array_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_value_array_get_type;

    /// <summary><c>guint gst_value_list_get_size(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint> gst_value_list_get_size;

    /// <summary><c>const GValue *gst_value_list_get_value(const GValue *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint, byte*> gst_value_list_get_value;

    /// <summary><c>guint gst_value_array_get_size(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint> gst_value_array_get_size;

    /// <summary><c>const GValue *gst_value_array_get_value(const GValue *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint, byte*> gst_value_array_get_value;

    /// <summary><c>gint gst_value_get_fraction_numerator(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int> gst_value_get_fraction_numerator;

    /// <summary><c>gint gst_value_get_fraction_denominator(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int> gst_value_get_fraction_denominator;

    /// <summary><c>gchar *gst_value_serialize(const GValue *)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, byte*> gst_value_serialize;

    /// <summary><c>void g_value_set_boxed(GValue *, gconstpointer)</c>, which copies or references the value.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*, void> g_value_set_boxed;

    /// <summary><c>void g_signal_query(guint, GSignalQuery *)</c></summary>
    public static delegate* unmanaged[Cdecl]<uint, byte*, void> g_signal_query;

    /// <summary><c>void g_signal_emitv(const GValue *instance_and_params, guint, GQuark, GValue *return_value)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint, uint, byte*, void> g_signal_emitv;

    /// <summary><c>void gst_pad_remove_probe(GstPad *, gulong)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, nuint, void> gst_pad_remove_probe;

    /// <summary><c>GstBuffer *gst_pad_probe_info_get_buffer(GstPadProbeInfo *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_pad_probe_info_get_buffer;

    /// <summary><c>gsize gst_buffer_get_size(GstBuffer *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, nuint> gst_buffer_get_size;

    /// <summary><c>void gst_element_release_request_pad(GstElement *, GstPad *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void> gst_element_release_request_pad;

    /// <summary><c>gboolean gst_element_sync_state_with_parent(GstElement *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_element_sync_state_with_parent;

    /// <summary><c>gboolean gst_buffer_has_flags(GstBuffer *, GstBufferFlags)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint, int> gst_buffer_has_flags;

    /// <summary><c>GType g_value_array_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> g_value_array_get_type;

    /// <summary><c>void gst_value_set_fraction(GValue *, gint, gint)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int, int, void> gst_value_set_fraction;

    /// <summary><c>GType gst_element_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_element_get_type;

    /// <summary><c>GstElementFactory *gst_element_factory_find(const gchar *)</c>, a reference the caller owns, or null.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> gst_element_factory_find;

    /// <summary><c>const GList *gst_element_factory_get_static_pad_templates(GstElementFactory *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_element_factory_get_static_pad_templates;

    /// <summary><c>GParamSpec **g_object_class_list_properties(GObjectClass *, guint *)</c>; the array is the caller's, the specs are not.</summary>
    public static delegate* unmanaged[Cdecl]<void*, uint*, void**> g_object_class_list_properties;

    /// <summary><c>GstEvent *gst_event_new_step(GstFormat, guint64 amount, gdouble rate, gboolean flush, gboolean intermediate)</c></summary>
    public static delegate* unmanaged[Cdecl]<int, ulong, double, int, int, void*> gst_event_new_step;

    /// <summary><c>GstEvent *gst_event_new_custom(GstEventType, GstStructure *)</c>, which takes the structure.</summary>
    public static delegate* unmanaged[Cdecl]<int, void*, void*> gst_event_new_custom;

    /// <summary><c>const GstStructure *gst_event_get_structure(GstEvent *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_event_get_structure;

    /// <summary><c>GstClock *gst_element_get_clock(GstElement *)</c>, a reference the caller owns, or null.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_element_get_clock;

    /// <summary><c>GstClockTime gst_clock_get_time(GstClock *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong> gst_clock_get_time;

    /// <summary><c>GstClockTime gst_element_get_base_time(GstElement *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong> gst_element_get_base_time;

    /// <summary><c>void gst_element_set_base_time(GstElement *, GstClockTime)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong, void> gst_element_set_base_time;

    /// <summary><c>void gst_element_set_start_time(GstElement *, GstClockTime)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong, void> gst_element_set_start_time;

    /// <summary><c>void gst_pipeline_use_clock(GstPipeline *, GstClock *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void> gst_pipeline_use_clock;

    /// <summary><c>void gst_pipeline_set_latency(GstPipeline *, GstClockTime)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong, void> gst_pipeline_set_latency;

    /// <summary><c>gboolean gst_bin_recalculate_latency(GstBin *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_bin_recalculate_latency;

    /// <summary><c>gboolean gst_element_query(GstElement *, GstQuery *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_element_query;

    /// <summary><c>GstQuery *gst_query_new_latency(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*> gst_query_new_latency;

    /// <summary><c>GstQuery *gst_query_new_seeking(GstFormat)</c></summary>
    public static delegate* unmanaged[Cdecl]<int, void*> gst_query_new_seeking;

    /// <summary><c>GstQuery *gst_query_new_buffering(GstFormat)</c></summary>
    public static delegate* unmanaged[Cdecl]<int, void*> gst_query_new_buffering;

    /// <summary><c>void gst_query_parse_latency(GstQuery *, gboolean *live, GstClockTime *min, GstClockTime *max)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, ulong*, ulong*, void> gst_query_parse_latency;

    /// <summary><c>void gst_query_parse_seeking(GstQuery *, GstFormat *, gboolean *seekable, gint64 *start, gint64 *end)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, int*, long*, long*, void> gst_query_parse_seeking;

    /// <summary><c>void gst_query_parse_buffering_percent(GstQuery *, gboolean *busy, gint *percent)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, int*, void> gst_query_parse_buffering_percent;

    /// <summary><c>GstPluginFeature *gst_registry_lookup_feature(GstRegistry *, const char *)</c>, a reference the caller owns, or null.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*> gst_registry_lookup_feature;

    /// <summary><c>gboolean gst_registry_scan_path(GstRegistry *, const gchar *)</c>: true when the registry changed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, int> gst_registry_scan_path;

    /// <summary><c>guint gst_plugin_feature_get_rank(GstPluginFeature *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint> gst_plugin_feature_get_rank;

    /// <summary><c>void gst_plugin_feature_set_rank(GstPluginFeature *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint, void> gst_plugin_feature_set_rank;

    /// <summary><c>void gst_message_parse_qos(GstMessage *, gboolean *live, guint64 *running_time, guint64 *stream_time, guint64 *timestamp, guint64 *duration)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, ulong*, ulong*, ulong*, ulong*, void> gst_message_parse_qos;

    /// <summary><c>void gst_message_parse_qos_values(GstMessage *, gint64 *jitter, gdouble *proportion, gint *quality)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, long*, double*, int*, void> gst_message_parse_qos_values;

    /// <summary><c>void gst_message_parse_qos_stats(GstMessage *, GstFormat *, guint64 *processed, guint64 *dropped)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, ulong*, ulong*, void> gst_message_parse_qos_stats;

    /// <summary><c>void gst_message_parse_progress(GstMessage *, GstProgressType *, gchar **code, gchar **text)</c>; both strings are the caller's.</summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, byte**, byte**, void> gst_message_parse_progress;

    /// <summary><c>void gst_message_parse_toc(GstMessage *, GstToc **, gboolean *updated)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, int*, void> gst_message_parse_toc;

    /// <summary><c>gboolean gst_message_parse_group_id(GstMessage *, guint *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint*, int> gst_message_parse_group_id;

    /// <summary><c>void gst_debug_add_log_function(GstLogFunction, gpointer, GDestroyNotify)</c></summary>
    public static delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<void*, int, byte*, byte*, int, void*, void*, void*, void>, void*, void*, void> gst_debug_add_log_function;

    /// <summary><c>guint gst_debug_remove_log_function(GstLogFunction)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint> gst_debug_remove_log_function;

    /// <summary><c>guint gst_debug_remove_log_function_by_data(gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint> gst_debug_remove_log_function_by_data;

    /// <summary><c>void gst_debug_set_threshold_from_string(const gchar *, gboolean reset)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int, void> gst_debug_set_threshold_from_string;

    /// <summary><c>GstDebugLevel gst_debug_get_default_threshold(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<int> gst_debug_get_default_threshold;

    /// <summary><c>void gst_debug_set_default_threshold(GstDebugLevel)</c></summary>
    public static delegate* unmanaged[Cdecl]<int, void> gst_debug_set_default_threshold;

    /// <summary><c>void gst_debug_unset_threshold_for_name(const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, void> gst_debug_unset_threshold_for_name;

    /// <summary><c>void gst_debug_set_active(gboolean)</c></summary>
    public static delegate* unmanaged[Cdecl]<int, void> gst_debug_set_active;

    /// <summary><c>const gchar *gst_debug_category_get_name(GstDebugCategory *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_debug_category_get_name;

    /// <summary><c>const gchar *gst_debug_message_get(GstDebugMessage *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_debug_message_get;

    /// <summary>The address of <c>gst_debug_log_default</c>, which prints the log to standard error.</summary>
    public static nint DefaultLogFunction;

    /// <summary><c>gboolean gst_element_set_locked_state(GstElement *, gboolean)</c>: a locked element does not follow its bin's state.</summary>
    public static delegate* unmanaged[Cdecl]<void*, int, int> gst_element_set_locked_state;

    /// <summary><c>void gst_message_parse_stream_collection(GstMessage *, GstStreamCollection **)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, void> gst_message_parse_stream_collection;

    /// <summary><c>guint gst_stream_collection_get_size(GstStreamCollection *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint> gst_stream_collection_get_size;

    /// <summary><c>GstStream *gst_stream_collection_get_stream(GstStreamCollection *, guint)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, uint, void*> gst_stream_collection_get_stream;

    /// <summary><c>const gchar *gst_stream_get_stream_id(GstStream *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_stream_get_stream_id;

    /// <summary><c>GstStreamType gst_stream_get_stream_type(GstStream *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_stream_get_stream_type;

    /// <summary><c>GstCaps *gst_stream_get_caps(GstStream *)</c>, a reference the caller owns, or null.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_stream_get_caps;

    /// <summary><c>GstDeviceMonitor *gst_device_monitor_new(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*> gst_device_monitor_new;

    /// <summary><c>guint gst_device_monitor_add_filter(GstDeviceMonitor *, const gchar *classes, GstCaps *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*, uint> gst_device_monitor_add_filter;

    /// <summary><c>gboolean gst_device_monitor_start(GstDeviceMonitor *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_device_monitor_start;

    /// <summary><c>void gst_device_monitor_stop(GstDeviceMonitor *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> gst_device_monitor_stop;

    /// <summary><c>GList *gst_device_monitor_get_devices(GstDeviceMonitor *)</c>: the list and a reference to each are the caller's.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_device_monitor_get_devices;

    /// <summary><c>GstBus *gst_device_monitor_get_bus(GstDeviceMonitor *)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_device_monitor_get_bus;

    /// <summary><c>gchar *gst_device_get_display_name(GstDevice *)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_device_get_display_name;

    /// <summary><c>gchar *gst_device_get_device_class(GstDevice *)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_device_get_device_class;

    /// <summary><c>GstCaps *gst_device_get_caps(GstDevice *)</c>, a reference the caller owns, or null.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_device_get_caps;

    /// <summary><c>GstStructure *gst_device_get_properties(GstDevice *)</c>, which the caller frees, or null.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_device_get_properties;

    /// <summary><c>GstElement *gst_device_create_element(GstDevice *, const gchar *name)</c>, floating.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*> gst_device_create_element;

    /// <summary><c>void gst_message_parse_device_added(GstMessage *, GstDevice **)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, void> gst_message_parse_device_added;

    /// <summary><c>void gst_message_parse_device_removed(GstMessage *, GstDevice **)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, void> gst_message_parse_device_removed;

    /// <summary><c>gpointer g_object_ref(gpointer)</c>, for objects that are not <c>GstObject</c>s.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> g_object_ref;

    /// <summary><c>GstCaps *gst_pad_query_caps(GstPad *, GstCaps *filter)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void*> gst_pad_query_caps;

    /// <summary><c>GstBuffer *gst_buffer_new_wrapped_full(GstMemoryFlags, gpointer data, gsize maxsize, gsize offset, gsize size, gpointer user_data, GDestroyNotify)</c></summary>
    public static delegate* unmanaged[Cdecl]<int, void*, nuint, nuint, nuint, void*, void*, void*> gst_buffer_new_wrapped_full;

    /// <summary><c>GstBuffer *gst_buffer_new(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*> gst_buffer_new;

    /// <summary><c>void gst_buffer_append_memory(GstBuffer *, GstMemory *)</c>, which takes the memory.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void> gst_buffer_append_memory;

    /// <summary><c>guint gst_buffer_n_memory(GstBuffer *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint> gst_buffer_n_memory;

    /// <summary><c>GstMemory *gst_buffer_peek_memory(GstBuffer *, guint)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, uint, void*> gst_buffer_peek_memory;

    /// <summary><c>void gst_mini_object_weak_ref(GstMiniObject *, GstMiniObjectNotify, gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, void*, void>, void*, void> gst_mini_object_weak_ref;

    /// <summary><c>gpointer gst_object_ref_sink(gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_object_ref_sink;

    /// <summary><c>void gst_object_unref(gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> gst_object_unref;

    /// <summary><c>void gst_util_set_object_arg(GObject *, const gchar *name, const gchar *value)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*, void> gst_util_set_object_arg;

    /// <summary><c>GstBus *gst_bus_new(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*> gst_bus_new;

    /// <summary><c>gboolean gst_bus_post(GstBus *, GstMessage *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_bus_post;

    /// <summary><c>GstMessage *gst_bus_timed_pop_filtered(GstBus *, GstClockTime, GstMessageType)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong, uint, void*> gst_bus_timed_pop_filtered;

    /// <summary><c>GstMessage *gst_message_new_application(GstObject *, GstStructure *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void*> gst_message_new_application;

    /// <summary><c>void gst_message_parse_error(GstMessage *, GError **, gchar **debug)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, byte**, void> gst_message_parse_error;

    /// <summary><c>void gst_mini_object_unref(GstMiniObject *)</c>, behind the message and sample macros.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void> gst_mini_object_unref;

    /// <summary><c>GstStructure *gst_structure_new_empty(const gchar *name)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> gst_structure_new_empty;

    /// <summary><c>const gchar *gst_structure_get_name(const GstStructure *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_structure_get_name;

    /// <summary><c>gboolean gst_structure_get_int(const GstStructure *, const gchar *, gint *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, int*, int> gst_structure_get_int;

    /// <summary><c>const gchar *gst_structure_get_string(const GstStructure *, const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*> gst_structure_get_string;

    /// <summary><c>gboolean gst_structure_get_fraction(const GstStructure *, const gchar *, gint *, gint *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, int*, int*, int> gst_structure_get_fraction;

    /// <summary><c>GstStructure *gst_caps_get_structure(const GstCaps *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint, void*> gst_caps_get_structure;

    /// <summary><c>gchar *gst_caps_to_string(const GstCaps *)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_caps_to_string;

    /// <summary><c>GstBuffer *gst_buffer_new_allocate(GstAllocator *, gsize, GstAllocationParams *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, nuint, void*, void*> gst_buffer_new_allocate;

    /// <summary><c>gboolean gst_buffer_map(GstBuffer *, GstMapInfo *, GstMapFlags)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, int, int> gst_buffer_map;

    /// <summary><c>void gst_buffer_unmap(GstBuffer *, GstMapInfo *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void> gst_buffer_unmap;

    /// <summary><c>GstRegistry *gst_registry_get(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*> gst_registry_get;

    /// <summary><c>GList *gst_registry_get_feature_list(GstRegistry *, GType)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, nuint, void*> gst_registry_get_feature_list;

    /// <summary><c>GType gst_element_factory_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_element_factory_get_type;

    /// <summary><c>void gst_plugin_feature_list_free(GList *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void> gst_plugin_feature_list_free;

    /// <summary><c>const gchar *gst_element_factory_get_metadata(GstElementFactory *, const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*> gst_element_factory_get_metadata;

    /// <summary><c>GstEvent *gst_event_new_seek(gdouble rate, GstFormat, GstSeekFlags, GstSeekType, gint64 start, GstSeekType, gint64 stop)</c></summary>
    public static delegate* unmanaged[Cdecl]<double, int, int, int, long, int, long, void*> gst_event_new_seek;

    /// <summary><c>GstEvent *gst_event_new_flush_start(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*> gst_event_new_flush_start;

    /// <summary><c>GstEvent *gst_event_new_flush_stop(gboolean reset_time)</c></summary>
    public static delegate* unmanaged[Cdecl]<int, void*> gst_event_new_flush_stop;

    /// <summary><c>GstEvent *gst_event_new_eos(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*> gst_event_new_eos;

    /// <summary><c>gboolean gst_element_send_event(GstElement *, GstEvent *)</c>, which takes the event.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_element_send_event;

    /// <summary><c>gboolean gst_pad_send_event(GstPad *, GstEvent *)</c>, which takes the event.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_pad_send_event;

    /// <summary>
    /// <c>gulong gst_pad_add_probe(GstPad *, GstPadProbeType, GstPadProbeCallback, gpointer, GDestroyNotify)</c>;
    /// the callback is <c>GstPadProbeReturn (*)(GstPad *, GstPadProbeInfo *, gpointer)</c>.
    /// </summary>
    public static delegate* unmanaged[Cdecl]<void*, int, delegate* unmanaged[Cdecl]<void*, void*, void*, int>, void*, void*, nuint> gst_pad_add_probe;

    /// <summary><c>GstEvent *gst_pad_probe_info_get_event(GstPadProbeInfo *)</c>, valid only in an event probe.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_pad_probe_info_get_event;

    /// <summary><c>gint gst_tag_list_n_tags(const GstTagList *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_tag_list_n_tags;

    /// <summary><c>const gchar *gst_tag_list_nth_tag_name(const GstTagList *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, uint, byte*> gst_tag_list_nth_tag_name;

    /// <summary><c>gboolean gst_tag_list_get_string(const GstTagList *, const gchar *, gchar **)</c>; the caller frees the string.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte**, int> gst_tag_list_get_string;

    /// <summary><c>gboolean gst_tag_exists(const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int> gst_tag_exists;

    /// <summary><c>GType gst_tag_get_type(const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, nuint> gst_tag_get_type;

    /// <summary><c>GType gst_tag_setter_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_tag_setter_get_type;

    /// <summary><c>void gst_tag_setter_add_tag_value(GstTagSetter *, GstTagMergeMode, const gchar *, const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int, byte*, byte*, void> gst_tag_setter_add_tag_value;

    /// <summary><c>void gst_tag_setter_set_tag_merge_mode(GstTagSetter *, GstTagMergeMode)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int, void> gst_tag_setter_set_tag_merge_mode;

    /// <summary><c>GList *gst_toc_get_entries(const GstToc *)</c>, borrowed from the TOC.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_toc_get_entries;

    /// <summary><c>GList *gst_toc_entry_get_sub_entries(const GstTocEntry *)</c>, borrowed from the entry.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_toc_entry_get_sub_entries;

    /// <summary><c>GstTocEntryType gst_toc_entry_get_entry_type(const GstTocEntry *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_toc_entry_get_entry_type;

    /// <summary><c>gboolean gst_toc_entry_get_start_stop_times(const GstTocEntry *, gint64 *, gint64 *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, long*, long*, int> gst_toc_entry_get_start_stop_times;

    /// <summary><c>GstTagList *gst_toc_entry_get_tags(const GstTocEntry *)</c>, borrowed from the entry.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_toc_entry_get_tags;

    // ----------------------------------------------------------- gstapp

    /// <summary><c>GstSample *gst_app_sink_try_pull_sample(GstAppSink *, GstClockTime timeout)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong, void*> gst_app_sink_try_pull_sample;

    /// <summary><c>gboolean gst_app_sink_is_eos(GstAppSink *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_app_sink_is_eos;

    /// <summary><c>GstPad *gst_element_get_static_pad(GstElement *, const gchar *)</c>, a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*> gst_element_get_static_pad;

    /// <summary><c>GstCaps *gst_pad_get_current_caps(GstPad *)</c>, a reference the caller owns, or null before negotiation.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_pad_get_current_caps;

    /// <summary><c>GstBuffer *gst_sample_get_buffer(GstSample *)</c>, borrowed from the sample.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_sample_get_buffer;

    /// <summary><c>GstCaps *gst_sample_get_caps(GstSample *)</c>, borrowed from the sample.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_sample_get_caps;

    /// <summary><c>gulong g_signal_connect_closure(gpointer, const gchar *detailed_signal, GClosure *, gboolean after)</c>; sinks the closure.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*, int, nuint> g_signal_connect_closure;

    /// <summary><c>void g_signal_handler_disconnect(gpointer, gulong)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, nuint, void> g_signal_handler_disconnect;

    /// <summary><c>guint g_signal_lookup(const gchar *name, GType)</c>, 0 when the type has no such signal; the name has no <c>::detail</c>.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, nuint, uint> g_signal_lookup;

    /// <summary><c>GClosure *g_cclosure_new(GCallback, gpointer, GClosureNotify)</c>, floating.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void*, void*> g_cclosure_new;

    /// <summary><c>void g_closure_set_meta_marshal(GClosure *, gpointer marshal_data, GClosureMarshal)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void*, void> g_closure_set_meta_marshal;

    /// <summary><c>void g_closure_add_finalize_notifier(GClosure *, gpointer, GClosureNotify)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void*, void> g_closure_add_finalize_notifier;

    /// <summary><c>GType g_type_fundamental(GType)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint, nuint> g_type_fundamental;

    /// <summary><c>const gchar *g_type_name(GType)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<nuint, byte*> g_type_name;

    /// <summary><c>const gchar *g_type_name_from_instance(GTypeInstance *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> g_type_name_from_instance;

    /// <summary><c>GType g_type_from_name(const gchar *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, nuint> g_type_from_name;

    /// <summary><c>gboolean g_value_get_boolean(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int> g_value_get_boolean;

    /// <summary><c>gint g_value_get_int(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int> g_value_get_int;

    /// <summary><c>guint g_value_get_uint(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint> g_value_get_uint;

    /// <summary><c>glong g_value_get_long(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, long> g_value_get_long;

    /// <summary><c>gulong g_value_get_ulong(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, ulong> g_value_get_ulong;

    /// <summary><c>gint64 g_value_get_int64(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, long> g_value_get_int64;

    /// <summary><c>guint64 g_value_get_uint64(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, ulong> g_value_get_uint64;

    /// <summary><c>gfloat g_value_get_float(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, float> g_value_get_float;

    /// <summary><c>gdouble g_value_get_double(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, double> g_value_get_double;

    /// <summary><c>const gchar *g_value_get_string(const GValue *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, byte*> g_value_get_string;

    /// <summary><c>gpointer g_value_get_object(const GValue *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> g_value_get_object;

    /// <summary><c>gpointer g_value_get_pointer(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> g_value_get_pointer;

    /// <summary><c>gpointer g_value_get_boxed(const GValue *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> g_value_get_boxed;

    /// <summary><c>gint g_value_get_enum(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int> g_value_get_enum;

    /// <summary><c>guint g_value_get_flags(const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint> g_value_get_flags;

    /// <summary><c>void g_value_set_boolean(GValue *, gboolean)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int, void> g_value_set_boolean;

    /// <summary><c>void g_value_set_int(GValue *, gint)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int, void> g_value_set_int;

    /// <summary><c>void g_value_set_int64(GValue *, gint64)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, long, void> g_value_set_int64;

    /// <summary><c>void g_value_set_enum(GValue *, gint)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, int, void> g_value_set_enum;

    /// <summary><c>void g_value_set_uint(GValue *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint, void> g_value_set_uint;

    /// <summary><c>void g_value_set_uint64(GValue *, guint64)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, ulong, void> g_value_set_uint64;

    /// <summary><c>void g_value_set_float(GValue *, gfloat)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, float, void> g_value_set_float;

    /// <summary><c>void g_value_set_double(GValue *, gdouble)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, double, void> g_value_set_double;

    /// <summary><c>void g_value_set_flags(GValue *, guint)</c></summary>
    public static delegate* unmanaged[Cdecl]<byte*, uint, void> g_value_set_flags;

    /// <summary><c>void g_value_set_object(GValue *, gpointer)</c>; the value takes its own reference.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*, void> g_value_set_object;

    /// <summary><c>GstElement *gst_parse_bin_from_description(const gchar *, gboolean ghost_unlinked_pads, GError **)</c>, floating.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, int, void**, void*> gst_parse_bin_from_description;

    /// <summary><c>gchar *gst_debug_bin_to_dot_data(GstBin *, GstDebugGraphDetails)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<void*, int, byte*> gst_debug_bin_to_dot_data;

    /// <summary><c>gpointer gst_object_ref(gpointer)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_object_ref;

    /// <summary><c>void g_object_set_property(GObject *, const gchar *, const GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*, void> g_object_set_property;

    /// <summary><c>void g_object_get_property(GObject *, const gchar *, GValue *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*, void> g_object_get_property;

    /// <summary><c>const GValue *g_param_spec_get_default_value(GParamSpec *)</c>, borrowed; its type is the property's type.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> g_param_spec_get_default_value;

    /// <summary><c>GstCaps *gst_caps_from_string(const gchar *)</c>, a reference the caller owns, or null for text that is not caps.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> gst_caps_from_string;

    /// <summary><c>GstFlowReturn gst_app_src_push_buffer(GstAppSrc *, GstBuffer *)</c>; takes the buffer, whatever it returns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_app_src_push_buffer;

    /// <summary><c>GstFlowReturn gst_app_src_end_of_stream(GstAppSrc *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int> gst_app_src_end_of_stream;

    /// <summary><c>void gst_app_src_set_caps(GstAppSrc *, const GstCaps *)</c>; takes its own reference.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void> gst_app_src_set_caps;

    /// <summary><c>GstCaps *gst_app_src_get_caps(GstAppSrc *)</c>; the caller releases them.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_app_src_get_caps;

    /// <summary><c>void gst_element_set_context(GstElement *, GstContext *)</c>; takes its own reference.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, void> gst_element_set_context;

    /// <summary><c>GstMessage *gst_bus_timed_pop(GstBus *, GstClockTime)</c>, any message type.</summary>
    public static delegate* unmanaged[Cdecl]<void*, ulong, void*> gst_bus_timed_pop;

    /// <summary><c>void gst_message_parse_warning(GstMessage *, GError **, gchar **debug)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, byte**, void> gst_message_parse_warning;

    /// <summary><c>void gst_message_parse_info(GstMessage *, GError **, gchar **debug)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, byte**, void> gst_message_parse_info;

    /// <summary><c>void gst_message_parse_state_changed(GstMessage *, GstState *old, GstState *new, GstState *pending)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, int*, int*, void> gst_message_parse_state_changed;

    /// <summary><c>void gst_message_parse_buffering(GstMessage *, gint *percent)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, int*, void> gst_message_parse_buffering;

    /// <summary><c>void gst_message_parse_tag(GstMessage *, GstTagList **)</c>; the list is a reference the caller owns.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void**, void> gst_message_parse_tag;

    /// <summary><c>const GstStructure *gst_message_get_structure(GstMessage *)</c>, borrowed from the message.</summary>
    public static delegate* unmanaged[Cdecl]<void*, void*> gst_message_get_structure;

    /// <summary><c>gchar *gst_structure_to_string(const GstStructure *)</c>, which the caller frees.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> gst_structure_to_string;

    /// <summary><c>GParamSpec *g_value_get_param(const GValue *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<byte*, void*> g_value_get_param;

    /// <summary><c>const gchar *g_param_spec_get_name(GParamSpec *)</c>, borrowed.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*> g_param_spec_get_name;

    /// <summary><c>GType gst_object_get_type(void)</c></summary>
    public static delegate* unmanaged[Cdecl]<nuint> gst_object_get_type;

    /// <summary>Reads a NUL-terminated string GLib allocated and frees it.</summary>
    public static string TakeString(byte* text)
    {
        if (text is null)
        {
            return string.Empty;
        }

        try
        {
            return Utf8.ToManagedOrEmpty(text);
        }
        finally
        {
            g_free(text);
        }
    }

    private static NativeModule? _video;
    private static NativeModule? _controller;

    /// <summary><c>gboolean gst_object_add_control_binding(GstObject *, GstControlBinding *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_object_add_control_binding;

    /// <summary><c>GstControlBinding *gst_object_get_control_binding(GstObject *, const gchar *)</c>, a reference the caller owns, or null.</summary>
    public static delegate* unmanaged[Cdecl]<void*, byte*, void*> gst_object_get_control_binding;

    /// <summary><c>gboolean gst_object_remove_control_binding(GstObject *, GstControlBinding *)</c></summary>
    public static delegate* unmanaged[Cdecl]<void*, void*, int> gst_object_remove_control_binding;

    /// <summary>
    /// Makes a property of an element or pad follow values over stream time, with <c>libgstcontroller</c>.
    /// </summary>
    /// <exception cref="NotSupportedException">The library is not installed.</exception>
    public static void BindControl(void* target, string property, string mode, IReadOnlyList<(TimeSpan Time, double Value)> points)
    {
        if (_controller is null && !NativeModule.TryLoad(["libgstcontroller-1.0.so.0", "libgstcontroller-1.0.so"], out _controller))
        {
            throw new NotSupportedException("libgstcontroller is not installed, so properties cannot be animated.");
        }

        var create = (delegate* unmanaged[Cdecl]<void*>)_controller!.GetExport("gst_interpolation_control_source_new");
        var add = (delegate* unmanaged[Cdecl]<void*, ulong, double, int>)_controller.GetExport("gst_timed_value_control_source_set");
        var bind = (delegate* unmanaged[Cdecl]<void*, byte*, void*, void*>)_controller.GetExport("gst_direct_control_binding_new_absolute");

        var source = create();
        gst_object_ref_sink(source);
        try
        {
            SetProperty(source, "mode", mode);
            foreach (var (time, value) in points)
            {
                add(source, (ulong)(time.Ticks * GstConstants.NanosecondsPerTick), value);
            }

            Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
            using var utf8 = new Utf8Scoped(property, scratch);
            gst_object_add_control_binding(target, bind(target, utf8.Pointer, source));
        }
        finally
        {
            gst_object_unref(source);
        }
    }


    /// <summary>
    /// Hands a native window (an X11 window id) to an element that implements <c>GstVideoOverlay</c>, such as
    /// <c>playbin</c> or <c>ximagesink</c>, so that it draws there instead of opening a window. libgstvideo is loaded
    /// here and not at start, since only this needs it.
    /// </summary>
    /// <returns>False when the element is not a video overlay.</returns>
    public static bool SetVideoOverlayWindow(void* element, nuint window)
    {
        _video ??= NativeModule.Load(GstConstants.BackendName, ["libgstvideo-1.0.so.0", "libgstvideo-1.0.so"]);
        var type = ((delegate* unmanaged[Cdecl]<nuint>)_video.GetExport("gst_video_overlay_get_type"))();
        if (g_type_check_instance_is_a(element, type) == 0)
        {
            return false;
        }

        ((delegate* unmanaged[Cdecl]<void*, nuint, void>)_video.GetExport("gst_video_overlay_set_window_handle"))(element, window);
        return true;
    }

    /// <summary>Sets one property of an element, converting the value from its string form.</summary>
    public static void SetProperty(void* element, string name, string value)
    {
        Span<byte> nameScratch = stackalloc byte[Utf8Scoped.StackThreshold];
        Span<byte> valueScratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var nameUtf8 = new Utf8Scoped(name, nameScratch);
        using var valueUtf8 = new Utf8Scoped(value, valueScratch);
        gst_util_set_object_arg(element, nameUtf8.Pointer, valueUtf8.Pointer);
    }

    /// <summary>Reads the message out of a <c>GError</c> and frees it.</summary>
    public static string TakeError(void* error)
    {
        if (error is null)
        {
            return string.Empty;
        }

        try
        {
            return GstLayout.MessageOfError(error);
        }
        finally
        {
            g_error_free(error);
        }
    }

    private static void TryInitialise()
    {
        if (_initialised)
        {
            return;
        }

        lock (Gate)
        {
            if (_initialised)
            {
                return;
            }

            try
            {
                Initialise();
            }
            catch (Exception ex)
            {
                _failure = ex;
            }
            finally
            {
                _initialised = true;
            }
        }
    }

    private static void Initialise()
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new MediaBackendUnavailableException(
                GstConstants.BackendName,
                "this backend binds the Linux library names; GStreamer on another platform needs its own names.");
        }

        if (nint.Size != 8)
        {
            throw new MediaBackendUnavailableException(
                GstConstants.BackendName, "only 64-bit processes are supported.");
        }

        GLib = NativeModule.Load(GstConstants.BackendName, ["libglib-2.0.so.0", "libglib-2.0.so"]);
        GObject = NativeModule.Load(GstConstants.BackendName, ["libgobject-2.0.so.0", "libgobject-2.0.so"]);
        Core = NativeModule.Load(GstConstants.BackendName, ["libgstreamer-1.0.so.0", "libgstreamer-1.0.so"]);
        App = NativeModule.Load(GstConstants.BackendName, ["libgstapp-1.0.so.0", "libgstapp-1.0.so"]);

        Bind();

        // gst_init_check reports a failure instead of aborting the process,
        // which gst_init would do.
        void* error = null;
        if (gst_init_check(null, null, &error) == 0)
        {
            throw new MediaBackendUnavailableException(
                GstConstants.BackendName, $"gst_init_check failed: {TakeError(error)}");
        }

        VersionString = TakeString(gst_version_string());
        GstLayout.Validate();
        GstEditing.InitialiseWithGStreamer();
    }

    private static void Bind()
    {
        g_free = (delegate* unmanaged[Cdecl]<void*, void>)GLib.GetExport(nameof(g_free));
        g_list_append = (delegate* unmanaged[Cdecl]<void*, void*, void*>)GLib.GetExport(nameof(g_list_append));
        g_list_free = (delegate* unmanaged[Cdecl]<void*, void>)GLib.GetExport(nameof(g_list_free));
        g_quark_from_string = (delegate* unmanaged[Cdecl]<byte*, uint>)GLib.GetExport(nameof(g_quark_from_string));
        g_error_new_literal = (delegate* unmanaged[Cdecl]<uint, int, byte*, void*>)GLib.GetExport(nameof(g_error_new_literal));
        g_error_free = (delegate* unmanaged[Cdecl]<void*, void>)GLib.GetExport(nameof(g_error_free));

        g_object_unref = (delegate* unmanaged[Cdecl]<void*, void>)GObject.GetExport(nameof(g_object_unref));
        g_object_class_find_property = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)GObject.GetExport(nameof(g_object_class_find_property));
        g_type_check_instance_is_a = (delegate* unmanaged[Cdecl]<void*, nuint, int>)GObject.GetExport(nameof(g_type_check_instance_is_a));
        g_value_init = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*>)GObject.GetExport(nameof(g_value_init));
        g_value_set_string = (delegate* unmanaged[Cdecl]<byte*, byte*, void>)GObject.GetExport(nameof(g_value_set_string));
        g_value_unset = (delegate* unmanaged[Cdecl]<byte*, void>)GObject.GetExport(nameof(g_value_unset));

        gst_init_check = (delegate* unmanaged[Cdecl]<int*, byte***, void**, int>)Core.GetExport(nameof(gst_init_check));
        gst_version_string = (delegate* unmanaged[Cdecl]<byte*>)Core.GetExport(nameof(gst_version_string));
        gst_parse_launch = (delegate* unmanaged[Cdecl]<byte*, void**, void*>)Core.GetExport(nameof(gst_parse_launch));
        gst_parse_launch_full = (delegate* unmanaged[Cdecl]<byte*, void*, int, void**, void*>)Core.GetExport(nameof(gst_parse_launch_full));
        gst_filename_to_uri = (delegate* unmanaged[Cdecl]<byte*, void**, byte*>)Core.GetExport(nameof(gst_filename_to_uri));
        gst_element_factory_make = (delegate* unmanaged[Cdecl]<byte*, byte*, void*>)Core.GetExport(nameof(gst_element_factory_make));
        gst_element_set_state = (delegate* unmanaged[Cdecl]<void*, int, int>)Core.GetExport(nameof(gst_element_set_state));
        gst_element_get_state = (delegate* unmanaged[Cdecl]<void*, int*, int*, ulong, int>)Core.GetExport(nameof(gst_element_get_state));
        gst_element_query_duration = (delegate* unmanaged[Cdecl]<void*, int, long*, int>)Core.GetExport(nameof(gst_element_query_duration));
        gst_element_query_position = (delegate* unmanaged[Cdecl]<void*, int, long*, int>)Core.GetExport(nameof(gst_element_query_position));
        gst_element_seek_simple = (delegate* unmanaged[Cdecl]<void*, int, int, long, int>)Core.GetExport(nameof(gst_element_seek_simple));
        gst_element_get_bus = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_element_get_bus));
        gst_bin_get_by_name = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)Core.GetExport(nameof(gst_bin_get_by_name));
        gst_object_get_name = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_object_get_name));
        gst_pipeline_new = (delegate* unmanaged[Cdecl]<byte*, void*>)Core.GetExport(nameof(gst_pipeline_new));
        gst_bin_add = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_bin_add));
        gst_element_link_pads = (delegate* unmanaged[Cdecl]<void*, byte*, void*, byte*, int>)Core.GetExport(nameof(gst_element_link_pads));
        gst_bin_remove = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_bin_remove));
        gst_element_unlink = (delegate* unmanaged[Cdecl]<void*, void*, void>)Core.GetExport(nameof(gst_element_unlink));
        gst_object_set_name = (delegate* unmanaged[Cdecl]<void*, byte*, int>)Core.GetExport(nameof(gst_object_set_name));
        gst_structure_from_string = (delegate* unmanaged[Cdecl]<byte*, byte**, void*>)Core.GetExport(nameof(gst_structure_from_string));
        gst_structure_free = (delegate* unmanaged[Cdecl]<void*, void>)Core.GetExport(nameof(gst_structure_free));
        gst_structure_n_fields = (delegate* unmanaged[Cdecl]<void*, int>)Core.GetExport(nameof(gst_structure_n_fields));
        gst_structure_nth_field_name = (delegate* unmanaged[Cdecl]<void*, uint, byte*>)Core.GetExport(nameof(gst_structure_nth_field_name));
        gst_structure_get_value = (delegate* unmanaged[Cdecl]<void*, byte*, byte*>)Core.GetExport(nameof(gst_structure_get_value));
        gst_structure_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_structure_get_type));
        gst_caps_get_size = (delegate* unmanaged[Cdecl]<void*, uint>)Core.GetExport(nameof(gst_caps_get_size));
        gst_caps_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_caps_get_type));
        gst_fraction_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_fraction_get_type));
        gst_value_list_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_value_list_get_type));
        gst_value_array_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_value_array_get_type));
        gst_value_list_get_size = (delegate* unmanaged[Cdecl]<byte*, uint>)Core.GetExport(nameof(gst_value_list_get_size));
        gst_value_list_get_value = (delegate* unmanaged[Cdecl]<byte*, uint, byte*>)Core.GetExport(nameof(gst_value_list_get_value));
        gst_value_array_get_size = (delegate* unmanaged[Cdecl]<byte*, uint>)Core.GetExport(nameof(gst_value_array_get_size));
        gst_value_array_get_value = (delegate* unmanaged[Cdecl]<byte*, uint, byte*>)Core.GetExport(nameof(gst_value_array_get_value));
        gst_value_get_fraction_numerator = (delegate* unmanaged[Cdecl]<byte*, int>)Core.GetExport(nameof(gst_value_get_fraction_numerator));
        gst_value_get_fraction_denominator = (delegate* unmanaged[Cdecl]<byte*, int>)Core.GetExport(nameof(gst_value_get_fraction_denominator));
        gst_value_serialize = (delegate* unmanaged[Cdecl]<byte*, byte*>)Core.GetExport(nameof(gst_value_serialize));
        g_value_set_boxed = (delegate* unmanaged[Cdecl]<byte*, void*, void>)GObject.GetExport(nameof(g_value_set_boxed));
        g_signal_query = (delegate* unmanaged[Cdecl]<uint, byte*, void>)GObject.GetExport(nameof(g_signal_query));
        g_signal_emitv = (delegate* unmanaged[Cdecl]<byte*, uint, uint, byte*, void>)GObject.GetExport(nameof(g_signal_emitv));
        gst_pad_remove_probe = (delegate* unmanaged[Cdecl]<void*, nuint, void>)Core.GetExport(nameof(gst_pad_remove_probe));
        gst_pad_probe_info_get_buffer = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_pad_probe_info_get_buffer));
        gst_buffer_get_size = (delegate* unmanaged[Cdecl]<void*, nuint>)Core.GetExport(nameof(gst_buffer_get_size));
        gst_element_release_request_pad = (delegate* unmanaged[Cdecl]<void*, void*, void>)Core.GetExport(nameof(gst_element_release_request_pad));
        gst_element_sync_state_with_parent = (delegate* unmanaged[Cdecl]<void*, int>)Core.GetExport(nameof(gst_element_sync_state_with_parent));
        gst_buffer_has_flags = (delegate* unmanaged[Cdecl]<void*, uint, int>)Core.GetExport(nameof(gst_buffer_has_flags));
        g_value_array_get_type = (delegate* unmanaged[Cdecl]<nuint>)GObject.GetExport(nameof(g_value_array_get_type));
        gst_value_set_fraction = (delegate* unmanaged[Cdecl]<byte*, int, int, void>)Core.GetExport(nameof(gst_value_set_fraction));
        gst_element_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_element_get_type));
        gst_element_factory_find = (delegate* unmanaged[Cdecl]<byte*, void*>)Core.GetExport(nameof(gst_element_factory_find));
        gst_element_factory_get_static_pad_templates = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_element_factory_get_static_pad_templates));
        g_object_class_list_properties = (delegate* unmanaged[Cdecl]<void*, uint*, void**>)GObject.GetExport(nameof(g_object_class_list_properties));
        gst_event_new_step = (delegate* unmanaged[Cdecl]<int, ulong, double, int, int, void*>)Core.GetExport(nameof(gst_event_new_step));
        gst_event_new_custom = (delegate* unmanaged[Cdecl]<int, void*, void*>)Core.GetExport(nameof(gst_event_new_custom));
        gst_event_get_structure = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_event_get_structure));
        gst_element_get_clock = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_element_get_clock));
        gst_clock_get_time = (delegate* unmanaged[Cdecl]<void*, ulong>)Core.GetExport(nameof(gst_clock_get_time));
        gst_element_get_base_time = (delegate* unmanaged[Cdecl]<void*, ulong>)Core.GetExport(nameof(gst_element_get_base_time));
        gst_element_set_base_time = (delegate* unmanaged[Cdecl]<void*, ulong, void>)Core.GetExport(nameof(gst_element_set_base_time));
        gst_element_set_start_time = (delegate* unmanaged[Cdecl]<void*, ulong, void>)Core.GetExport(nameof(gst_element_set_start_time));
        gst_pipeline_use_clock = (delegate* unmanaged[Cdecl]<void*, void*, void>)Core.GetExport(nameof(gst_pipeline_use_clock));
        gst_pipeline_set_latency = (delegate* unmanaged[Cdecl]<void*, ulong, void>)Core.GetExport(nameof(gst_pipeline_set_latency));
        gst_bin_recalculate_latency = (delegate* unmanaged[Cdecl]<void*, int>)Core.GetExport(nameof(gst_bin_recalculate_latency));
        gst_element_query = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_element_query));
        gst_query_new_latency = (delegate* unmanaged[Cdecl]<void*>)Core.GetExport(nameof(gst_query_new_latency));
        gst_query_new_seeking = (delegate* unmanaged[Cdecl]<int, void*>)Core.GetExport(nameof(gst_query_new_seeking));
        gst_query_new_buffering = (delegate* unmanaged[Cdecl]<int, void*>)Core.GetExport(nameof(gst_query_new_buffering));
        gst_query_parse_latency = (delegate* unmanaged[Cdecl]<void*, int*, ulong*, ulong*, void>)Core.GetExport(nameof(gst_query_parse_latency));
        gst_query_parse_seeking = (delegate* unmanaged[Cdecl]<void*, int*, int*, long*, long*, void>)Core.GetExport(nameof(gst_query_parse_seeking));
        gst_query_parse_buffering_percent = (delegate* unmanaged[Cdecl]<void*, int*, int*, void>)Core.GetExport(nameof(gst_query_parse_buffering_percent));
        gst_registry_lookup_feature = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)Core.GetExport(nameof(gst_registry_lookup_feature));
        gst_registry_scan_path = (delegate* unmanaged[Cdecl]<void*, byte*, int>)Core.GetExport(nameof(gst_registry_scan_path));
        gst_plugin_feature_get_rank = (delegate* unmanaged[Cdecl]<void*, uint>)Core.GetExport(nameof(gst_plugin_feature_get_rank));
        gst_plugin_feature_set_rank = (delegate* unmanaged[Cdecl]<void*, uint, void>)Core.GetExport(nameof(gst_plugin_feature_set_rank));
        gst_message_parse_qos = (delegate* unmanaged[Cdecl]<void*, int*, ulong*, ulong*, ulong*, ulong*, void>)Core.GetExport(nameof(gst_message_parse_qos));
        gst_message_parse_qos_values = (delegate* unmanaged[Cdecl]<void*, long*, double*, int*, void>)Core.GetExport(nameof(gst_message_parse_qos_values));
        gst_message_parse_qos_stats = (delegate* unmanaged[Cdecl]<void*, int*, ulong*, ulong*, void>)Core.GetExport(nameof(gst_message_parse_qos_stats));
        gst_message_parse_progress = (delegate* unmanaged[Cdecl]<void*, int*, byte**, byte**, void>)Core.GetExport(nameof(gst_message_parse_progress));
        gst_message_parse_toc = (delegate* unmanaged[Cdecl]<void*, void**, int*, void>)Core.GetExport(nameof(gst_message_parse_toc));
        gst_message_parse_group_id = (delegate* unmanaged[Cdecl]<void*, uint*, int>)Core.GetExport(nameof(gst_message_parse_group_id));
        gst_debug_add_log_function = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<void*, int, byte*, byte*, int, void*, void*, void*, void>, void*, void*, void>)Core.GetExport(nameof(gst_debug_add_log_function));
        gst_debug_remove_log_function = (delegate* unmanaged[Cdecl]<void*, uint>)Core.GetExport(nameof(gst_debug_remove_log_function));
        gst_debug_remove_log_function_by_data = (delegate* unmanaged[Cdecl]<void*, uint>)Core.GetExport(nameof(gst_debug_remove_log_function_by_data));
        gst_debug_set_threshold_from_string = (delegate* unmanaged[Cdecl]<byte*, int, void>)Core.GetExport(nameof(gst_debug_set_threshold_from_string));
        gst_debug_get_default_threshold = (delegate* unmanaged[Cdecl]<int>)Core.GetExport(nameof(gst_debug_get_default_threshold));
        gst_debug_set_default_threshold = (delegate* unmanaged[Cdecl]<int, void>)Core.GetExport(nameof(gst_debug_set_default_threshold));
        gst_debug_unset_threshold_for_name = (delegate* unmanaged[Cdecl]<byte*, void>)Core.GetExport(nameof(gst_debug_unset_threshold_for_name));
        gst_debug_set_active = (delegate* unmanaged[Cdecl]<int, void>)Core.GetExport(nameof(gst_debug_set_active));
        gst_debug_category_get_name = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_debug_category_get_name));
        gst_debug_message_get = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_debug_message_get));
        DefaultLogFunction = (nint)Core.GetExport("gst_debug_log_default");
        gst_object_add_control_binding = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_object_add_control_binding));
        gst_object_get_control_binding = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)Core.GetExport(nameof(gst_object_get_control_binding));
        gst_object_remove_control_binding = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_object_remove_control_binding));
        gst_element_set_locked_state = (delegate* unmanaged[Cdecl]<void*, int, int>)Core.GetExport(nameof(gst_element_set_locked_state));
        gst_message_parse_stream_collection = (delegate* unmanaged[Cdecl]<void*, void**, void>)Core.GetExport(nameof(gst_message_parse_stream_collection));
        gst_stream_collection_get_size = (delegate* unmanaged[Cdecl]<void*, uint>)Core.GetExport(nameof(gst_stream_collection_get_size));
        gst_stream_collection_get_stream = (delegate* unmanaged[Cdecl]<void*, uint, void*>)Core.GetExport(nameof(gst_stream_collection_get_stream));
        gst_stream_get_stream_id = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_stream_get_stream_id));
        gst_stream_get_stream_type = (delegate* unmanaged[Cdecl]<void*, int>)Core.GetExport(nameof(gst_stream_get_stream_type));
        gst_stream_get_caps = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_stream_get_caps));
        gst_device_monitor_new = (delegate* unmanaged[Cdecl]<void*>)Core.GetExport(nameof(gst_device_monitor_new));
        gst_device_monitor_add_filter = (delegate* unmanaged[Cdecl]<void*, byte*, void*, uint>)Core.GetExport(nameof(gst_device_monitor_add_filter));
        gst_device_monitor_start = (delegate* unmanaged[Cdecl]<void*, int>)Core.GetExport(nameof(gst_device_monitor_start));
        gst_device_monitor_stop = (delegate* unmanaged[Cdecl]<void*, void>)Core.GetExport(nameof(gst_device_monitor_stop));
        gst_device_monitor_get_devices = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_device_monitor_get_devices));
        gst_device_monitor_get_bus = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_device_monitor_get_bus));
        gst_device_get_display_name = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_device_get_display_name));
        gst_device_get_device_class = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_device_get_device_class));
        gst_device_get_caps = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_device_get_caps));
        gst_device_get_properties = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_device_get_properties));
        gst_device_create_element = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)Core.GetExport(nameof(gst_device_create_element));
        gst_message_parse_device_added = (delegate* unmanaged[Cdecl]<void*, void**, void>)Core.GetExport(nameof(gst_message_parse_device_added));
        gst_message_parse_device_removed = (delegate* unmanaged[Cdecl]<void*, void**, void>)Core.GetExport(nameof(gst_message_parse_device_removed));
        g_object_ref = (delegate* unmanaged[Cdecl]<void*, void*>)GObject.GetExport(nameof(g_object_ref));
        gst_pad_query_caps = (delegate* unmanaged[Cdecl]<void*, void*, void*>)Core.GetExport(nameof(gst_pad_query_caps));
        gst_buffer_new_wrapped_full = (delegate* unmanaged[Cdecl]<int, void*, nuint, nuint, nuint, void*, void*, void*>)Core.GetExport(nameof(gst_buffer_new_wrapped_full));
        gst_buffer_new = (delegate* unmanaged[Cdecl]<void*>)Core.GetExport(nameof(gst_buffer_new));
        gst_buffer_append_memory = (delegate* unmanaged[Cdecl]<void*, void*, void>)Core.GetExport(nameof(gst_buffer_append_memory));
        gst_buffer_n_memory = (delegate* unmanaged[Cdecl]<void*, uint>)Core.GetExport(nameof(gst_buffer_n_memory));
        gst_buffer_peek_memory = (delegate* unmanaged[Cdecl]<void*, uint, void*>)Core.GetExport(nameof(gst_buffer_peek_memory));
        gst_mini_object_weak_ref = (delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, void*, void>, void*, void>)Core.GetExport(nameof(gst_mini_object_weak_ref));
        gst_object_ref_sink = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_object_ref_sink));
        gst_object_unref = (delegate* unmanaged[Cdecl]<void*, void>)Core.GetExport(nameof(gst_object_unref));
        gst_util_set_object_arg = (delegate* unmanaged[Cdecl]<void*, byte*, byte*, void>)Core.GetExport(nameof(gst_util_set_object_arg));
        gst_bus_new = (delegate* unmanaged[Cdecl]<void*>)Core.GetExport(nameof(gst_bus_new));
        gst_bus_post = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_bus_post));
        gst_bus_timed_pop_filtered = (delegate* unmanaged[Cdecl]<void*, ulong, uint, void*>)Core.GetExport(nameof(gst_bus_timed_pop_filtered));
        gst_message_new_application = (delegate* unmanaged[Cdecl]<void*, void*, void*>)Core.GetExport(nameof(gst_message_new_application));
        gst_message_parse_error = (delegate* unmanaged[Cdecl]<void*, void**, byte**, void>)Core.GetExport(nameof(gst_message_parse_error));
        gst_mini_object_unref = (delegate* unmanaged[Cdecl]<void*, void>)Core.GetExport(nameof(gst_mini_object_unref));
        gst_structure_new_empty = (delegate* unmanaged[Cdecl]<byte*, void*>)Core.GetExport(nameof(gst_structure_new_empty));
        gst_structure_get_name = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_structure_get_name));
        gst_structure_get_int = (delegate* unmanaged[Cdecl]<void*, byte*, int*, int>)Core.GetExport(nameof(gst_structure_get_int));
        gst_structure_get_string = (delegate* unmanaged[Cdecl]<void*, byte*, byte*>)Core.GetExport(nameof(gst_structure_get_string));
        gst_structure_get_fraction = (delegate* unmanaged[Cdecl]<void*, byte*, int*, int*, int>)Core.GetExport(nameof(gst_structure_get_fraction));
        gst_caps_get_structure = (delegate* unmanaged[Cdecl]<void*, uint, void*>)Core.GetExport(nameof(gst_caps_get_structure));
        gst_caps_to_string = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_caps_to_string));
        gst_buffer_new_allocate = (delegate* unmanaged[Cdecl]<void*, nuint, void*, void*>)Core.GetExport(nameof(gst_buffer_new_allocate));
        gst_buffer_map = (delegate* unmanaged[Cdecl]<void*, byte*, int, int>)Core.GetExport(nameof(gst_buffer_map));
        gst_buffer_unmap = (delegate* unmanaged[Cdecl]<void*, byte*, void>)Core.GetExport(nameof(gst_buffer_unmap));
        gst_registry_get = (delegate* unmanaged[Cdecl]<void*>)Core.GetExport(nameof(gst_registry_get));
        gst_registry_get_feature_list = (delegate* unmanaged[Cdecl]<void*, nuint, void*>)Core.GetExport(nameof(gst_registry_get_feature_list));
        gst_element_factory_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_element_factory_get_type));
        gst_plugin_feature_list_free = (delegate* unmanaged[Cdecl]<void*, void>)Core.GetExport(nameof(gst_plugin_feature_list_free));
        gst_element_factory_get_metadata = (delegate* unmanaged[Cdecl]<void*, byte*, byte*>)Core.GetExport(nameof(gst_element_factory_get_metadata));
        gst_event_new_seek = (delegate* unmanaged[Cdecl]<double, int, int, int, long, int, long, void*>)Core.GetExport(nameof(gst_event_new_seek));
        gst_event_new_flush_start = (delegate* unmanaged[Cdecl]<void*>)Core.GetExport(nameof(gst_event_new_flush_start));
        gst_event_new_flush_stop = (delegate* unmanaged[Cdecl]<int, void*>)Core.GetExport(nameof(gst_event_new_flush_stop));
        gst_event_new_eos = (delegate* unmanaged[Cdecl]<void*>)Core.GetExport(nameof(gst_event_new_eos));
        gst_pad_send_event = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_pad_send_event));
        gst_element_send_event = (delegate* unmanaged[Cdecl]<void*, void*, int>)Core.GetExport(nameof(gst_element_send_event));
        gst_pad_add_probe = (delegate* unmanaged[Cdecl]<void*, int, delegate* unmanaged[Cdecl]<void*, void*, void*, int>, void*, void*, nuint>)Core.GetExport(nameof(gst_pad_add_probe));
        gst_pad_probe_info_get_event = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_pad_probe_info_get_event));
        gst_tag_list_n_tags = (delegate* unmanaged[Cdecl]<void*, int>)Core.GetExport(nameof(gst_tag_list_n_tags));
        gst_tag_list_nth_tag_name = (delegate* unmanaged[Cdecl]<void*, uint, byte*>)Core.GetExport(nameof(gst_tag_list_nth_tag_name));
        gst_tag_list_get_string = (delegate* unmanaged[Cdecl]<void*, byte*, byte**, int>)Core.GetExport(nameof(gst_tag_list_get_string));
        gst_tag_exists = (delegate* unmanaged[Cdecl]<byte*, int>)Core.GetExport(nameof(gst_tag_exists));
        gst_tag_get_type = (delegate* unmanaged[Cdecl]<byte*, nuint>)Core.GetExport(nameof(gst_tag_get_type));
        gst_tag_setter_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_tag_setter_get_type));
        gst_tag_setter_add_tag_value = (delegate* unmanaged[Cdecl]<void*, int, byte*, byte*, void>)Core.GetExport(nameof(gst_tag_setter_add_tag_value));
        gst_tag_setter_set_tag_merge_mode = (delegate* unmanaged[Cdecl]<void*, int, void>)Core.GetExport(nameof(gst_tag_setter_set_tag_merge_mode));
        gst_toc_get_entries = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_toc_get_entries));
        gst_toc_entry_get_sub_entries = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_toc_entry_get_sub_entries));
        gst_toc_entry_get_entry_type = (delegate* unmanaged[Cdecl]<void*, int>)Core.GetExport(nameof(gst_toc_entry_get_entry_type));
        gst_toc_entry_get_start_stop_times = (delegate* unmanaged[Cdecl]<void*, long*, long*, int>)Core.GetExport(nameof(gst_toc_entry_get_start_stop_times));
        gst_toc_entry_get_tags = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_toc_entry_get_tags));

        gst_app_sink_try_pull_sample = (delegate* unmanaged[Cdecl]<void*, ulong, void*>)App.GetExport(nameof(gst_app_sink_try_pull_sample));
        gst_app_sink_is_eos = (delegate* unmanaged[Cdecl]<void*, int>)App.GetExport(nameof(gst_app_sink_is_eos));
        gst_element_get_static_pad = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)Core.GetExport(nameof(gst_element_get_static_pad));
        gst_pad_get_current_caps = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_pad_get_current_caps));
        gst_sample_get_buffer = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_sample_get_buffer));
        gst_sample_get_caps = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_sample_get_caps));
        g_value_get_param = (delegate* unmanaged[Cdecl]<byte*, void*>)GObject.GetExport(nameof(g_value_get_param));
        g_param_spec_get_name = (delegate* unmanaged[Cdecl]<void*, byte*>)GObject.GetExport(nameof(g_param_spec_get_name));
        gst_object_get_type = (delegate* unmanaged[Cdecl]<nuint>)Core.GetExport(nameof(gst_object_get_type));
        g_signal_connect_closure = (delegate* unmanaged[Cdecl]<void*, byte*, void*, int, nuint>)GObject.GetExport(nameof(g_signal_connect_closure));
        g_signal_handler_disconnect = (delegate* unmanaged[Cdecl]<void*, nuint, void>)GObject.GetExport(nameof(g_signal_handler_disconnect));
        g_signal_lookup = (delegate* unmanaged[Cdecl]<byte*, nuint, uint>)GObject.GetExport(nameof(g_signal_lookup));
        g_cclosure_new = (delegate* unmanaged[Cdecl]<void*, void*, void*, void*>)GObject.GetExport(nameof(g_cclosure_new));
        g_closure_set_meta_marshal = (delegate* unmanaged[Cdecl]<void*, void*, void*, void>)GObject.GetExport(nameof(g_closure_set_meta_marshal));
        g_closure_add_finalize_notifier = (delegate* unmanaged[Cdecl]<void*, void*, void*, void>)GObject.GetExport(nameof(g_closure_add_finalize_notifier));
        g_type_fundamental = (delegate* unmanaged[Cdecl]<nuint, nuint>)GObject.GetExport(nameof(g_type_fundamental));
        g_type_name = (delegate* unmanaged[Cdecl]<nuint, byte*>)GObject.GetExport(nameof(g_type_name));
        g_type_name_from_instance = (delegate* unmanaged[Cdecl]<void*, byte*>)GObject.GetExport(nameof(g_type_name_from_instance));
        g_type_from_name = (delegate* unmanaged[Cdecl]<byte*, nuint>)GObject.GetExport(nameof(g_type_from_name));
        g_value_get_boolean = (delegate* unmanaged[Cdecl]<byte*, int>)GObject.GetExport(nameof(g_value_get_boolean));
        g_value_get_int = (delegate* unmanaged[Cdecl]<byte*, int>)GObject.GetExport(nameof(g_value_get_int));
        g_value_get_uint = (delegate* unmanaged[Cdecl]<byte*, uint>)GObject.GetExport(nameof(g_value_get_uint));
        g_value_get_long = (delegate* unmanaged[Cdecl]<byte*, long>)GObject.GetExport(nameof(g_value_get_long));
        g_value_get_ulong = (delegate* unmanaged[Cdecl]<byte*, ulong>)GObject.GetExport(nameof(g_value_get_ulong));
        g_value_get_int64 = (delegate* unmanaged[Cdecl]<byte*, long>)GObject.GetExport(nameof(g_value_get_int64));
        g_value_get_uint64 = (delegate* unmanaged[Cdecl]<byte*, ulong>)GObject.GetExport(nameof(g_value_get_uint64));
        g_value_get_float = (delegate* unmanaged[Cdecl]<byte*, float>)GObject.GetExport(nameof(g_value_get_float));
        g_value_get_double = (delegate* unmanaged[Cdecl]<byte*, double>)GObject.GetExport(nameof(g_value_get_double));
        g_value_get_string = (delegate* unmanaged[Cdecl]<byte*, byte*>)GObject.GetExport(nameof(g_value_get_string));
        g_value_get_object = (delegate* unmanaged[Cdecl]<byte*, void*>)GObject.GetExport(nameof(g_value_get_object));
        g_value_get_pointer = (delegate* unmanaged[Cdecl]<byte*, void*>)GObject.GetExport(nameof(g_value_get_pointer));
        g_value_get_boxed = (delegate* unmanaged[Cdecl]<byte*, void*>)GObject.GetExport(nameof(g_value_get_boxed));
        g_value_get_enum = (delegate* unmanaged[Cdecl]<byte*, int>)GObject.GetExport(nameof(g_value_get_enum));
        g_value_get_flags = (delegate* unmanaged[Cdecl]<byte*, uint>)GObject.GetExport(nameof(g_value_get_flags));
        g_value_set_boolean = (delegate* unmanaged[Cdecl]<byte*, int, void>)GObject.GetExport(nameof(g_value_set_boolean));
        g_value_set_int = (delegate* unmanaged[Cdecl]<byte*, int, void>)GObject.GetExport(nameof(g_value_set_int));
        g_value_set_int64 = (delegate* unmanaged[Cdecl]<byte*, long, void>)GObject.GetExport(nameof(g_value_set_int64));
        g_value_set_enum = (delegate* unmanaged[Cdecl]<byte*, int, void>)GObject.GetExport(nameof(g_value_set_enum));
        g_value_set_uint = (delegate* unmanaged[Cdecl]<byte*, uint, void>)GObject.GetExport(nameof(g_value_set_uint));
        g_value_set_uint64 = (delegate* unmanaged[Cdecl]<byte*, ulong, void>)GObject.GetExport(nameof(g_value_set_uint64));
        g_value_set_float = (delegate* unmanaged[Cdecl]<byte*, float, void>)GObject.GetExport(nameof(g_value_set_float));
        g_value_set_double = (delegate* unmanaged[Cdecl]<byte*, double, void>)GObject.GetExport(nameof(g_value_set_double));
        g_value_set_flags = (delegate* unmanaged[Cdecl]<byte*, uint, void>)GObject.GetExport(nameof(g_value_set_flags));
        g_value_set_object = (delegate* unmanaged[Cdecl]<byte*, void*, void>)GObject.GetExport(nameof(g_value_set_object));
        gst_parse_bin_from_description = (delegate* unmanaged[Cdecl]<byte*, int, void**, void*>)Core.GetExport(nameof(gst_parse_bin_from_description));
        gst_object_ref = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_object_ref));
        gst_debug_bin_to_dot_data = (delegate* unmanaged[Cdecl]<void*, int, byte*>)Core.GetExport(nameof(gst_debug_bin_to_dot_data));
        g_object_set_property = (delegate* unmanaged[Cdecl]<void*, byte*, byte*, void>)GObject.GetExport(nameof(g_object_set_property));
        g_object_get_property = (delegate* unmanaged[Cdecl]<void*, byte*, byte*, void>)GObject.GetExport(nameof(g_object_get_property));
        g_param_spec_get_default_value = (delegate* unmanaged[Cdecl]<void*, byte*>)GObject.GetExport(nameof(g_param_spec_get_default_value));
        gst_caps_from_string = (delegate* unmanaged[Cdecl]<byte*, void*>)Core.GetExport(nameof(gst_caps_from_string));
        gst_app_src_push_buffer = (delegate* unmanaged[Cdecl]<void*, void*, int>)App.GetExport(nameof(gst_app_src_push_buffer));
        gst_app_src_end_of_stream = (delegate* unmanaged[Cdecl]<void*, int>)App.GetExport(nameof(gst_app_src_end_of_stream));
        gst_app_src_set_caps = (delegate* unmanaged[Cdecl]<void*, void*, void>)App.GetExport(nameof(gst_app_src_set_caps));
        gst_app_src_get_caps = (delegate* unmanaged[Cdecl]<void*, void*>)App.GetExport(nameof(gst_app_src_get_caps));
        gst_element_set_context = (delegate* unmanaged[Cdecl]<void*, void*, void>)Core.GetExport(nameof(gst_element_set_context));
        gst_bus_timed_pop = (delegate* unmanaged[Cdecl]<void*, ulong, void*>)Core.GetExport(nameof(gst_bus_timed_pop));
        gst_message_parse_warning = (delegate* unmanaged[Cdecl]<void*, void**, byte**, void>)Core.GetExport(nameof(gst_message_parse_warning));
        gst_message_parse_info = (delegate* unmanaged[Cdecl]<void*, void**, byte**, void>)Core.GetExport(nameof(gst_message_parse_info));
        gst_message_parse_state_changed = (delegate* unmanaged[Cdecl]<void*, int*, int*, int*, void>)Core.GetExport(nameof(gst_message_parse_state_changed));
        gst_message_parse_buffering = (delegate* unmanaged[Cdecl]<void*, int*, void>)Core.GetExport(nameof(gst_message_parse_buffering));
        gst_message_parse_tag = (delegate* unmanaged[Cdecl]<void*, void**, void>)Core.GetExport(nameof(gst_message_parse_tag));
        gst_message_get_structure = (delegate* unmanaged[Cdecl]<void*, void*>)Core.GetExport(nameof(gst_message_get_structure));
        gst_structure_to_string = (delegate* unmanaged[Cdecl]<void*, byte*>)Core.GetExport(nameof(gst_structure_to_string));
    }
}
