using System.Globalization;

namespace UGEVR.Controller;

internal static partial class Program
{
    private static readonly string[] CalibrationFields =
    [
        "calibration_state", "calibration_camera_selection", "calibration_source", "calibration_revision",
        "calibration_operation", "calibration_horizontal_m", "calibration_height_m", "calibration_yaw_deg",
        "calibration_horizon_xyzw"
    ];

    private static bool IsRecenter(string? operation) =>
        operation is "true" or "position" or "horizontal" or "height" or "yaw" or "horizon" or "rotation" or "reset-horizon";

    private static double CalibrationNumber(string? field)
    {
        if (!double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            throw new FormatException("Invalid calibration number.");
        return number;
    }

    private static double[] CalibrationVector(string? field, int count)
    {
        var components = field?.Split(',');
        if (components?.Length != count) throw new FormatException("Invalid calibration vector.");
        return components.Select(CalibrationNumber).ToArray();
    }

    private static void CheckCalibration(Dictionary<string,string> producer, Dictionary<string,string> view, long ack)
    {
        if (!CalibrationFields.Any(producer.ContainsKey)) return; // Older producer.
        var state = producer.GetValueOrDefault("calibration_state");
        if (state is not ("uncalibrated" or "calibrated") ||
            !long.TryParse(producer.GetValueOrDefault("calibration_camera_selection"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var selection) || selection < 0)
            throw new FormatException("Invalid calibration state or camera selection.");
        if (state == "uncalibrated")
        {
            if (selection != 0 || CalibrationFields.Skip(2).Any(producer.ContainsKey))
                throw new FormatException("Uncalibrated producer reported a calibration snapshot.");
        }
        else
        {
            var source = producer.GetValueOrDefault("calibration_source");
            var operation = producer.GetValueOrDefault("calibration_operation");
            if (source is not ("initial" or "shortcut" or "session") ||
                !long.TryParse(producer.GetValueOrDefault("calibration_revision"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var revision) || revision < 0 || revision > ack ||
                (revision == 0 ? operation != "none" || source == "session" : !IsRecenter(operation) || source == "initial"))
                throw new FormatException("Invalid calibration operation or revision.");
            _ = CalibrationVector(producer.GetValueOrDefault("calibration_horizontal_m"), 2);
            _ = CalibrationNumber(producer.GetValueOrDefault("calibration_height_m"));
            var yaw = CalibrationNumber(producer.GetValueOrDefault("calibration_yaw_deg"));
            var horizon = CalibrationVector(producer.GetValueOrDefault("calibration_horizon_xyzw"), 4);
            if (yaw is < -180.000001 or > 180.000001 || Math.Abs(horizon.Sum(value => value * value) - 1) > 0.000001)
                throw new FormatException("Invalid calibration yaw or horizon.");
        }
        foreach (var field in CalibrationFields)
            if (producer.TryGetValue(field, out var value)) view[field] = value;
    }
}
