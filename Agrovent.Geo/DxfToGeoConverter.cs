using System.Globalization;
using System.Text;

namespace Agrovent.Geo
{
    /// <summary>Результат преобразования: GEO и DXF, оба без линий сгибов.</summary>
    public sealed class GeoConversionResult
    {
        public byte[] GeoBytes { get; init; } = Array.Empty<byte>();
        public string CleanDxfText { get; init; } = string.Empty;
        public int OuterContourCount { get; init; }
        public int InnerContourCount { get; init; }
        public int PointCount { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
    }

    /// <summary>
    /// Маршрут DXF -> GEO. Поддерживаются LINE, CIRCLE, ARC, POLYLINE, LWPOLYLINE и SPLINE.
    /// NURBS-сплайны преобразуются в линейные сегменты с ограниченной ошибкой хорды;
    /// кривые, которые SolidWorks экспортировал набором VERTEX, сохраняют исходную дискретизацию.
    /// Для SPI DXF берётся только слой SPI_UNF-UP; сгибы исключаются также из итогового DXF.
    /// </summary>
    public static class DxfToGeoConverter
    {
        public static GeoConversionResult ConvertFile(string dxfPath, string name, double thickness)
        {
            if (string.IsNullOrWhiteSpace(dxfPath))
                throw new ArgumentException("Не указан DXF", nameof(dxfPath));
            if (!(thickness > 0))
                throw new ArgumentException("Толщина листа должна быть больше нуля", nameof(thickness));

            // Latin-1 сохраняет байты ANSI 1:1; числа, коды и технические слои ASCII читаются корректно.
            var text = File.ReadAllText(dxfPath, Encoding.Latin1);
            var pairs = ParsePairs(text);
            var entities = ParseEntities(pairs);
            var hasSpiCutLayer = entities.Any(e => e.Layer == "SPI_UNF-UP");

            bool IsCutLayer(DxfEntity entity) => hasSpiCutLayer
                ? entity.Layer == "SPI_UNF-UP"
                : !IsBendLayer(entity.Layer);

            var unsupportedCut = entities
                .Where(e => IsCutLayer(e) && e.Kind == "ELLIPSE")
                .Select(e => e.Kind)
                .Distinct()
                .ToList();
            if (unsupportedCut.Count > 0)
                throw new NotSupportedException(
                    "Непреобразованные ELLIPSE не поддерживаются. Выгрузите их из SolidWorks как POLYLINE: "
                    + string.Join(", ", unsupportedCut));

            foreach (var entity in entities)
                entity.IsCut = IsCutLayer(entity) && entity.Kind is
                    "LINE" or "CIRCLE" or "ARC" or "POLYLINE" or "LWPOLYLINE" or "SPLINE" or "VERTEX" or "SEQEND";

            var cut = entities.Where(e => e.IsCut).ToList();
            if (cut.Count == 0)
                throw new InvalidDataException("В DXF не найдены контуры реза");

            var rawSegments = new List<Segment>();
            var rawCircles = new List<Circle>();
            for (var i = 0; i < cut.Count; i++)
            {
                var entity = cut[i];
                switch (entity.Kind)
                {
                    case "LINE":
                        AddSegment(rawSegments, new LineSegment(
                            new Point2(entity.Number(10), entity.Number(20)),
                            new Point2(entity.Number(11), entity.Number(21))));
                        break;
                    case "CIRCLE":
                        rawCircles.Add(new Circle(
                            new Point2(entity.Number(10), entity.Number(20)), entity.Number(40)));
                        break;
                    case "ARC":
                        rawSegments.Add(CreateArc(
                            new Point2(entity.Number(10), entity.Number(20)), entity.Number(40),
                            entity.Number(50), entity.Number(51)));
                        break;
                    case "SPLINE":
                        AddSpline(entity, rawSegments);
                        break;
                    case "LWPOLYLINE":
                        AddLightweightPolyline(entity, rawSegments);
                        break;
                    case "POLYLINE":
                        var vertices = new List<DxfEntity>();
                        var closed = (entity.Integer(70) & 1) != 0;
                        while (i + 1 < cut.Count && cut[i + 1].Kind == "VERTEX")
                            vertices.Add(cut[++i]);
                        if (i + 1 < cut.Count && cut[i + 1].Kind == "SEQEND")
                            i++;
                        AddPolyline(vertices.Select(v => new PolylineVertex(
                                new Point2(v.Number(10), v.Number(20)), v.NumberOrDefault(42))).ToList(),
                            closed, rawSegments);
                        break;
                }
            }

            if (rawSegments.Count == 0)
                throw new InvalidDataException("Не найден внешний замкнутый контур из LINE/ARC/POLYLINE");
            if (rawCircles.Any(c => !(c.Radius > 0)))
                throw new InvalidDataException("Окружность контура имеет нулевой радиус");

            var allPoints = rawSegments.SelectMany(x => x.BoundingPoints())
                .Concat(rawCircles.SelectMany(c => c.BoundingPoints()))
                .ToList();
            var offset = new Point2(allPoints.Min(p => p.X), allPoints.Min(p => p.Y));
            var segments = rawSegments.Select(x => x.Move(offset)).ToList();
            var circles = rawCircles.Select(x => new Circle(Move(x.Center, offset), x.Radius)).ToList();
            var loops = Stitch(segments);
            if (loops.Count == 0)
                throw new InvalidDataException("Не найден внешний замкнутый контур");

            var outerIndex = Enumerable.Range(0, loops.Count)
                .OrderByDescending(i => Math.Abs(Area(loops[i])))
                .First();
            var outer = loops[outerIndex];
            var inner = loops.Where((_, i) => i != outerIndex).ToList();
            var outerPolygon = Flatten(outer);

            foreach (var loop in inner)
            {
                if (!PointInPolygon(loop[0].Start, outerPolygon))
                    throw new NotSupportedException("Найдено несколько внешних контуров/тел — такая деталь пока не поддерживается");
            }
            foreach (var circle in circles)
            {
                if (!PointInPolygon(circle.Center, outerPolygon))
                    throw new NotSupportedException("Окружность находится вне внешнего контура — проверьте состав DXF");
            }

            if (Area(outer) < 0)
                outer = Reverse(outer);
            for (var i = 0; i < inner.Count; i++)
            {
                if (Area(inner[i]) > 0)
                    inner[i] = Reverse(inner[i]);
            }

            var bboxPoints = outer.Concat(inner.SelectMany(x => x)).SelectMany(x => x.BoundingPoints())
                .Concat(circles.SelectMany(c => c.BoundingPoints()))
                .ToList();
            var min = new Point2(bboxPoints.Min(p => p.X), bboxPoints.Min(p => p.Y));
            var max = new Point2(bboxPoints.Max(p => p.X), bboxPoints.Max(p => p.Y));

            var writer = new GeoWriter(string.IsNullOrWhiteSpace(name)
                ? Path.GetFileNameWithoutExtension(dxfPath)
                : name, thickness);
            var geo = writer.Build(outer, inner, circles, min, max, out var pointCount);
            var cleanDxf = RebuildWithoutNonCutEntities(pairs, entities);

            return new GeoConversionResult
            {
                GeoBytes = geo,
                CleanDxfText = cleanDxf,
                OuterContourCount = 1,
                InnerContourCount = inner.Count + circles.Count,
                PointCount = pointCount,
                Width = max.X - min.X,
                Height = max.Y - min.Y
            };
        }

        private static bool IsBendLayer(string layer)
        {
            if (layer.Contains("SPI_UNF-HID", StringComparison.OrdinalIgnoreCase))
                return true;
            return layer.Contains("BEND", StringComparison.OrdinalIgnoreCase)
                || layer.Contains("SGIB", StringComparison.OrdinalIgnoreCase)
                || layer.Contains("FOLD", StringComparison.OrdinalIgnoreCase);
        }

        private static ArcSegment CreateArc(Point2 center, double radius, double startDegrees, double endDegrees)
        {
            if (!(radius > 0))
                throw new InvalidDataException("Дуга контура имеет нулевой радиус");
            var start = startDegrees * Math.PI / 180.0;
            var end = endDegrees * Math.PI / 180.0;
            return new ArcSegment(center, radius, true,
                new Point2(center.X + radius * Math.Cos(start), center.Y + radius * Math.Sin(start)),
                new Point2(center.X + radius * Math.Cos(end), center.Y + radius * Math.Sin(end)));
        }

        private static void AddSpline(DxfEntity entity, List<Segment> result)
        {
            const double chordTolerance = 0.01; // DXF детали экспортируется в миллиметрах.
            const int maxDepth = 18;

            var degree = entity.Integer(71);
            var x = entity.Numbers(10);
            var y = entity.Numbers(20);
            if (x.Count == 0)
                throw new NotSupportedException("SPLINE только с fit-точками не поддерживается: нужны управляющие точки");
            if (degree < 1 || x.Count != y.Count || x.Count < degree + 1)
                throw new InvalidDataException("SPLINE: некорректная степень или набор управляющих точек");

            var controlPoints = x.Select((value, i) => new Point2(value, y[i])).ToList();
            var knots = entity.Numbers(40);
            if (knots.Count != controlPoints.Count + degree + 1)
                throw new InvalidDataException(
                    $"SPLINE: ожидалось {controlPoints.Count + degree + 1} узлов, получено {knots.Count}");
            var weights = entity.Numbers(41);
            if (weights.Count == 0)
                weights = Enumerable.Repeat(1.0, controlPoints.Count).ToList();
            if (weights.Count != controlPoints.Count || weights.Any(w => Math.Abs(w) < 1e-15))
                throw new InvalidDataException("SPLINE: некорректный набор весов управляющих точек");

            var domainStart = knots[degree];
            var domainEnd = knots[controlPoints.Count];
            if (!(domainEnd > domainStart))
                throw new InvalidDataException("SPLINE: пустая параметрическая область");

            // Каждый ненулевой интервал узлов обрабатываем отдельно. На таком интервале
            // NURBS является одним рациональным полиномиальным сегментом без внутренних изломов.
            var parameters = knots.Where(k => k >= domainStart && k <= domainEnd)
                .Distinct().OrderBy(k => k).ToList();
            var samples = new List<Point2> { Evaluate(domainStart) };
            for (var i = 0; i + 1 < parameters.Count; i++)
            {
                var a = parameters[i];
                var b = parameters[i + 1];
                if (!(b > a))
                    continue;
                FlattenSpan(a, Evaluate(a), b, Evaluate(b), 0, samples);
            }

            for (var i = 0; i + 1 < samples.Count; i++)
                AddSegment(result, new LineSegment(samples[i], samples[i + 1]));
            var closed = (entity.IntegerOrDefault(70) & 1) != 0;
            if (closed && samples.Count > 1 && samples[0] != samples[^1])
                AddSegment(result, new LineSegment(samples[^1], samples[0]));

            Point2 Evaluate(double parameter)
            {
                var lastSpan = controlPoints.Count - 1;
                int span;
                if (parameter >= knots[lastSpan + 1])
                {
                    span = lastSpan;
                }
                else if (parameter <= knots[degree])
                {
                    span = degree;
                }
                else
                {
                    var low = degree;
                    var high = lastSpan + 1;
                    while (high - low > 1)
                    {
                        var middle = (low + high) / 2;
                        if (knots[middle] <= parameter)
                            low = middle;
                        else
                            high = middle;
                    }
                    span = low;
                }

                // Алгоритм де Боора; для рационального сплайна вычисления идут
                // в однородных координатах, затем результат делится на вес.
                var points = new Point2[degree + 1];
                var homogeneousWeights = new double[degree + 1];
                for (var j = 0; j <= degree; j++)
                {
                    var index = span - degree + j;
                    var weight = weights[index];
                    points[j] = new Point2(controlPoints[index].X * weight, controlPoints[index].Y * weight);
                    homogeneousWeights[j] = weight;
                }
                for (var level = 1; level <= degree; level++)
                {
                    for (var j = degree; j >= level; j--)
                    {
                        var knotIndex = span - degree + j;
                        var denominator = knots[knotIndex + degree - level + 1] - knots[knotIndex];
                        var alpha = Math.Abs(denominator) < 1e-15
                            ? 0
                            : (parameter - knots[knotIndex]) / denominator;
                        points[j] = new Point2(
                            (1 - alpha) * points[j - 1].X + alpha * points[j].X,
                            (1 - alpha) * points[j - 1].Y + alpha * points[j].Y);
                        homogeneousWeights[j] = (1 - alpha) * homogeneousWeights[j - 1]
                            + alpha * homogeneousWeights[j];
                    }
                }
                var resultWeight = homogeneousWeights[degree];
                if (Math.Abs(resultWeight) < 1e-15)
                    throw new InvalidDataException("SPLINE: нулевой однородный вес при вычислении кривой");
                return new Point2(points[degree].X / resultWeight, points[degree].Y / resultWeight);
            }

            void FlattenSpan(double a, Point2 start, double b, Point2 end, int depth, List<Point2> output)
            {
                var middle = (a + b) / 2;
                var middlePoint = Evaluate(middle);
                var quarterPoint = Evaluate(a + (b - a) / 4);
                var threeQuarterPoint = Evaluate(a + (b - a) * 3 / 4);
                var error = Math.Max(
                    DistanceToSegment(middlePoint, start, end),
                    Math.Max(DistanceToSegment(quarterPoint, start, end),
                        DistanceToSegment(threeQuarterPoint, start, end)));
                if (error <= chordTolerance || depth >= maxDepth)
                {
                    output.Add(end);
                    return;
                }

                FlattenSpan(a, start, middle, middlePoint, depth + 1, output);
                FlattenSpan(middle, middlePoint, b, end, depth + 1, output);
            }

            static double DistanceToSegment(Point2 point, Point2 start, Point2 end)
            {
                var dx = end.X - start.X;
                var dy = end.Y - start.Y;
                var lengthSquared = dx * dx + dy * dy;
                if (lengthSquared < 1e-24)
                    return Math.Sqrt((point.X - start.X) * (point.X - start.X)
                        + (point.Y - start.Y) * (point.Y - start.Y));
                var projection = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared;
                projection = Math.Max(0, Math.Min(1, projection));
                var nearestX = start.X + projection * dx;
                var nearestY = start.Y + projection * dy;
                return Math.Sqrt((point.X - nearestX) * (point.X - nearestX)
                    + (point.Y - nearestY) * (point.Y - nearestY));
            }
        }

        private static void AddLightweightPolyline(DxfEntity entity, List<Segment> result)
        {
            var x = entity.Numbers(10);
            var y = entity.Numbers(20);
            if (x.Count != y.Count)
                throw new InvalidDataException("LWPOLYLINE: количество координат X и Y не совпадает");
            var bulges = entity.Numbers(42);
            var vertices = x.Select((value, i) => new PolylineVertex(
                new Point2(value, y[i]), i < bulges.Count ? bulges[i] : 0)).ToList();
            AddPolyline(vertices, (entity.IntegerOrDefault(70) & 1) != 0, result);
        }

        private static void AddPolyline(List<PolylineVertex> vertices, bool closed, List<Segment> result)
        {
            if (vertices.Count < 2)
                throw new InvalidDataException("POLYLINE содержит меньше двух вершин");
            var segmentCount = closed ? vertices.Count : vertices.Count - 1;
            for (var i = 0; i < segmentCount; i++)
            {
                var current = vertices[i];
                var next = vertices[(i + 1) % vertices.Count];
                if (current.Point == next.Point)
                    continue;
                AddSegment(result, Math.Abs(current.Bulge) < 1e-12
                    ? new LineSegment(current.Point, next.Point)
                    : CreateBulgeArc(current.Point, next.Point, current.Bulge));
            }
        }

        /// <summary>DXF bulge = tan(угла дуги / 4); знак задаёт направление CCW/CW.</summary>
        private static ArcSegment CreateBulgeArc(Point2 start, Point2 end, double bulge)
        {
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var chord = Math.Sqrt(dx * dx + dy * dy);
            if (!(chord > 0))
                throw new InvalidDataException("Нулевая хорда bulge-дуги");
            var absoluteBulge = Math.Abs(bulge);
            var radius = chord * (1 + absoluteBulge * absoluteBulge) / (4 * absoluteBulge);
            var centerDistance = chord * (1 - bulge * bulge) / (4 * bulge);
            var center = new Point2(
                (start.X + end.X) / 2 - dy / chord * centerDistance,
                (start.Y + end.Y) / 2 + dx / chord * centerDistance);
            return new ArcSegment(center, radius, bulge > 0, start, end);
        }

        private static void AddSegment(List<Segment> result, Segment segment)
        {
            if (segment.Start != segment.End)
                result.Add(segment);
        }

        private static Point2 Move(Point2 p, Point2 offset)
            => Snap(new Point2(p.X - offset.X, p.Y - offset.Y));

        // SolidWorks даёт на стыках расхождения порядка 1e-14…1e-10 мм.
        // Округление до 1e-6 мм устраняет числовой шум, не влияя на точность резки.
        private static Point2 Snap(Point2 p)
            => new(Math.Round(p.X, 6), Math.Round(p.Y, 6));

        private static List<DxfPair> ParsePairs(string text)
        {
            var lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            if (lines.Length % 2 != 0 && string.IsNullOrEmpty(lines[^1]))
                Array.Resize(ref lines, lines.Length - 1);
            if (lines.Length % 2 != 0)
                throw new InvalidDataException("Некорректный DXF: нечётное число строк");

            var result = new List<DxfPair>(lines.Length / 2);
            for (var i = 0; i < lines.Length; i += 2)
            {
                if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                    throw new InvalidDataException($"Некорректный код DXF в строке {i + 1}");
                result.Add(new DxfPair(code, lines[i + 1]));
            }
            return result;
        }

        private static List<DxfEntity> ParseEntities(List<DxfPair> pairs)
        {
            var inEntities = false;
            var result = new List<DxfEntity>();
            DxfEntity? current = null;
            for (var i = 0; i < pairs.Count; i++)
            {
                var pair = pairs[i];
                if (!inEntities)
                {
                    if (pair.Code == 2 && pair.Value.Trim() == "ENTITIES")
                        inEntities = true;
                    continue;
                }

                if (pair.Code == 0)
                {
                    if (current != null)
                    {
                        current.EndPair = i;
                        result.Add(current);
                        current = null;
                    }
                    if (pair.Value.Trim() == "ENDSEC")
                        break;
                    current = new DxfEntity(pair.Value.Trim()) { StartPair = i };
                }
                else if (current != null)
                {
                    if (!current.Values.TryGetValue(pair.Code, out var values))
                        current.Values[pair.Code] = values = new List<string>();
                    values.Add(pair.Value.Trim());
                }
            }
            return result;
        }

        private static string RebuildWithoutNonCutEntities(List<DxfPair> pairs, List<DxfEntity> entities)
        {
            var removedPairs = new HashSet<int>();
            foreach (var entity in entities.Where(e => !e.IsCut))
            {
                for (var i = entity.StartPair; i < entity.EndPair; i++)
                    removedPairs.Add(i);
            }

            var sb = new StringBuilder(pairs.Count * 12);
            for (var i = 0; i < pairs.Count; i++)
            {
                if (removedPairs.Contains(i))
                    continue;
                sb.Append(pairs[i].Code.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                sb.Append(pairs[i].Value).Append("\r\n");
            }
            return sb.ToString();
        }

        private static List<List<Segment>> Stitch(List<Segment> segments)
        {
            var unused = new HashSet<int>(Enumerable.Range(0, segments.Count));
            var adjacency = new Dictionary<Point2, List<int>>();
            for (var i = 0; i < segments.Count; i++)
            {
                Add(segments[i].Start, i);
                Add(segments[i].End, i);
            }

            var bad = adjacency.Where(x => x.Value.Count != 2).Select(x => x.Key).Take(5).ToList();
            if (bad.Count > 0)
                throw new InvalidDataException(
                    "Контуры не замкнуты или имеют ветвления. Проверьте DXF и отсутствие линий сгибов: "
                    + string.Join("; ", bad.Select(p => $"({p.X}; {p.Y})")));

            var loops = new List<List<Segment>>();
            while (unused.Count > 0)
            {
                var first = unused.First();
                var edge = segments[first];
                unused.Remove(first);
                var loop = new List<Segment> { edge };
                var current = edge.End;
                while (current != loop[0].Start)
                {
                    var candidates = adjacency[current].Where(unused.Contains).ToList();
                    if (candidates.Count != 1)
                        throw new InvalidDataException($"Не удалось замкнуть контур в точке {current}");
                    var nextIndex = candidates[0];
                    unused.Remove(nextIndex);
                    var next = segments[nextIndex];
                    next = next.Start == current ? next : next.Reverse();
                    loop.Add(next);
                    current = next.End;
                }
                loops.Add(loop);
            }
            return loops;

            void Add(Point2 point, int index)
            {
                if (!adjacency.TryGetValue(point, out var list))
                    adjacency[point] = list = new List<int>();
                list.Add(index);
            }
        }

        private static List<Segment> Reverse(List<Segment> loop)
            => loop.AsEnumerable().Reverse().Select(s => s.Reverse()).ToList();

        private static double Area(List<Segment> loop)
            => loop.Sum(s => s.AreaContribution());

        private static List<Point2> Flatten(List<Segment> loop)
        {
            var result = new List<Point2>();
            foreach (var segment in loop)
            {
                var samples = segment.SamplePoints().ToList();
                result.AddRange(samples.Take(samples.Count - 1));
            }
            return result;
        }

        private static bool PointInPolygon(Point2 point, List<Point2> polygon)
        {
            var inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var a = polygon[i];
                var b = polygon[j];
                if ((a.Y > point.Y) != (b.Y > point.Y)
                    && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        private static double NormalizeAngle(double angle)
        {
            angle %= Math.PI * 2;
            return angle < 0 ? angle + Math.PI * 2 : angle;
        }

        private sealed record DxfPair(int Code, string Value);
        private sealed record Point2(double X, double Y)
        {
            public override string ToString() => $"{X.ToString(CultureInfo.InvariantCulture)}; {Y.ToString(CultureInfo.InvariantCulture)}";
        }
        private sealed record Circle(Point2 Center, double Radius)
        {
            public IEnumerable<Point2> BoundingPoints()
            {
                yield return new Point2(Center.X - Radius, Center.Y - Radius);
                yield return new Point2(Center.X + Radius, Center.Y + Radius);
            }
        }
        private sealed record PolylineVertex(Point2 Point, double Bulge);

        private abstract record Segment(Point2 Start, Point2 End)
        {
            public abstract Segment Reverse();
            public abstract Segment Move(Point2 offset);
            public abstract double AreaContribution();
            public abstract IEnumerable<Point2> BoundingPoints();
            public abstract IEnumerable<Point2> SamplePoints();
        }

        private sealed record LineSegment(Point2 A, Point2 B) : Segment(A, B)
        {
            public override Segment Reverse() => new LineSegment(End, Start);
            public override Segment Move(Point2 offset) => new LineSegment(DxfToGeoConverter.Move(Start, offset), DxfToGeoConverter.Move(End, offset));
            public override double AreaContribution() => (Start.X * End.Y - End.X * Start.Y) / 2;
            public override IEnumerable<Point2> BoundingPoints()
            {
                yield return Start;
                yield return End;
            }
            public override IEnumerable<Point2> SamplePoints()
            {
                yield return Start;
                yield return End;
            }
        }

        private sealed record ArcSegment(Point2 Center, double Radius, bool IsCounterClockwise, Point2 A, Point2 B)
            : Segment(A, B)
        {
            private double StartAngle => Math.Atan2(Start.Y - Center.Y, Start.X - Center.X);
            private double EndAngle => Math.Atan2(End.Y - Center.Y, End.X - Center.X);
            private double Sweep => IsCounterClockwise
                ? NormalizeAngle(EndAngle - StartAngle)
                : -NormalizeAngle(StartAngle - EndAngle);

            public override Segment Reverse() => new ArcSegment(Center, Radius, !IsCounterClockwise, End, Start);
            public override Segment Move(Point2 offset) => new ArcSegment(
                DxfToGeoConverter.Move(Center, offset), Radius, IsCounterClockwise,
                DxfToGeoConverter.Move(Start, offset), DxfToGeoConverter.Move(End, offset));

            public override double AreaContribution()
            {
                // Интеграл 1/2 * (x*dy-y*dx) вдоль дуги, включая площадь сектора.
                var start = StartAngle;
                var end = start + Sweep;
                return (Radius * (Center.X * (Math.Sin(end) - Math.Sin(start))
                    + Center.Y * (Math.Cos(start) - Math.Cos(end)))
                    + Radius * Radius * Sweep) / 2;
            }

            public override IEnumerable<Point2> BoundingPoints()
            {
                yield return Start;
                yield return End;
                for (var quadrant = 0; quadrant < 4; quadrant++)
                {
                    var angle = quadrant * Math.PI / 2;
                    if (ContainsAngle(angle))
                        yield return new Point2(Center.X + Radius * Math.Cos(angle), Center.Y + Radius * Math.Sin(angle));
                }
            }

            public override IEnumerable<Point2> SamplePoints()
            {
                yield return Start;
                var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(Sweep) / (Math.PI / 36))); // не более 5 градусов
                for (var i = 1; i < steps; i++)
                {
                    var angle = StartAngle + Sweep * i / steps;
                    yield return new Point2(Center.X + Radius * Math.Cos(angle), Center.Y + Radius * Math.Sin(angle));
                }
                yield return End;
            }

            private bool ContainsAngle(double angle)
            {
                var distance = NormalizeAngle(angle - StartAngle);
                return IsCounterClockwise
                    ? distance <= Sweep + 1e-10
                    : NormalizeAngle(StartAngle - angle) <= -Sweep + 1e-10;
            }
        }

        private sealed class DxfEntity
        {
            public DxfEntity(string kind) => Kind = kind;
            public string Kind { get; }
            public Dictionary<int, List<string>> Values { get; } = new();
            public int StartPair { get; init; }
            public int EndPair { get; set; }
            public bool IsCut { get; set; }
            public string Layer => One(8) ?? string.Empty;
            public double Number(int code) => double.Parse(One(code)
                ?? throw new InvalidDataException($"У {Kind} отсутствует код {code}"),
                NumberStyles.Float, CultureInfo.InvariantCulture);
            public double NumberOrDefault(int code) => One(code) == null ? 0 : Number(code);
            public int Integer(int code) => int.Parse(One(code)
                ?? throw new InvalidDataException($"У {Kind} отсутствует код {code}"),
                NumberStyles.Integer, CultureInfo.InvariantCulture);
            public int IntegerOrDefault(int code) => One(code) == null ? 0 : Integer(code);
            public List<double> Numbers(int code) => Values.TryGetValue(code, out var values)
                ? values.Select(v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToList()
                : new List<double>();
            private string? One(int code) => Values.TryGetValue(code, out var values) ? values.FirstOrDefault() : null;
        }

        private sealed class GeoWriter
        {
            private readonly string _name;
            private readonly double _thickness;
            private readonly List<Point2> _points = new();
            private readonly Dictionary<Point2, int> _pointIds = new();
            private readonly StringBuilder _sb = new();

            public GeoWriter(string name, double thickness)
            {
                _name = name;
                _thickness = thickness;
            }

            public byte[] Build(List<Segment> outer, List<List<Segment>> inner,
                List<Circle> circles, Point2 min, Point2 max, out int pointCount)
            {
                foreach (var segment in outer.Concat(inner.SelectMany(x => x)))
                {
                    Id(segment.Start);
                    Id(segment.End);
                    if (segment is ArcSegment arc)
                        Id(arc.Center);
                }
                foreach (var circle in circles)
                    Id(circle.Center);

                var material = $"Neutral-{(int)Math.Round(_thickness * 10)}";
                L("#~1"); L("1.03"); L("1"); L(DateTime.Now.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture));
                L(V(min)); L(V(max)); L("0.0000000000"); L("1"); L("0.0000100000"); L("0"); L("1"); L("##~~");
                L("#~11"); L(_name); L(); L(); L("Agrovent"); L(); L(material);
                L(_thickness.ToString("0.000", CultureInfo.InvariantCulture));
                L(); L(); L("All"); L(); L(); L("0"); L(); L("1"); L(); L(); L("0"); L("0"); L(); L("##~~"); L("#~END");
                L("#~3"); L(_name); L(); L();
                L("0.0000000000 0.0000000000 1.0000000000");
                L("1.0000000000 0.0000000000 0.0000000000 0.0000000000");
                L("0.0000000000 1.0000000000 0.0000000000 0.0000000000");
                L("0.0000000000 0.0000000000 1.0000000000 0.0000000000");
                L("0.0000000000 0.0000000000 0.0000000000 1.0000000000");
                L(V(min)); L(V(max)); L(V(min)); L("0.0000000000");
                L((1 + inner.Count + circles.Count).ToString(CultureInfo.InvariantCulture));
                L("0"); L("0"); L("0"); L("0"); L("##~~");
                L("#~30"); L("ANSI_CODEPAGE@1251"); L("AUFTR@"); L("BEZCH@"); L($"IDENT@{_name}");
                L("MASCH@All"); L("WERKSTOFF@Neutral"); L($"MAT@{material}"); L("ROTALLOWED@");
                L("BEARB@Agrovent"); L("TKUND@"); L("RGLWK@"); L("TABS@"); L("#~TTINFO_END");
                L("#~31");
                for (var i = 0; i < _points.Count; i++)
                {
                    L("P"); L((i + 1).ToString(CultureInfo.InvariantCulture)); L(V(_points[i])); L("|~");
                }
                L("##~~");

                var number = 0;
                Contour(outer, null, false, ref number, inner.Count + circles.Count);
                foreach (var loop in inner)
                    Contour(loop, null, true, ref number, 0);
                foreach (var circle in circles)
                    Contour(null, circle, true, ref number, 0);

                // Сгибы намеренно не выгружаются: только контуры реза.
                L("#~END"); L("#~EOF");
                pointCount = _points.Count;
                return Cp1251.GetBytes(_sb.ToString());
            }

            private void Contour(List<Segment>? loop, Circle? circle, bool isInner, ref int number, int innerCount)
            {
                number++;
                Point2 cmin, cmax;
                if (circle != null)
                {
                    cmin = new Point2(circle.Center.X - circle.Radius, circle.Center.Y - circle.Radius);
                    cmax = new Point2(circle.Center.X + circle.Radius, circle.Center.Y + circle.Radius);
                }
                else
                {
                    var points = loop!.SelectMany(s => s.BoundingPoints()).ToList();
                    cmin = new Point2(points.Min(p => p.X), points.Min(p => p.Y));
                    cmax = new Point2(points.Max(p => p.X), points.Max(p => p.Y));
                }

                L("#~33"); L(); L($"{number} 24 {(isInner ? 1 : 0)}");
                L(innerCount.ToString(CultureInfo.InvariantCulture)); L($"0 0 {(isInner ? -1 : 1)}");
                L(V(cmin)); L(V(cmax)); L("0.0000000000 0.0000000000 0.0000000000");
                L("0.0000000000"); L(isInner ? "1" : "0"); L("##~~"); L("#~331");
                if (circle != null)
                {
                    L("CIR"); L("1 0"); L(Id(circle.Center).ToString(CultureInfo.InvariantCulture)); L(F(circle.Radius)); L("|~");
                }
                else
                {
                    foreach (var segment in loop!)
                    {
                        if (segment is ArcSegment arc)
                        {
                            L("ARC"); L("1 0");
                            L($"{Id(arc.Center)} {Id(arc.Start)} {Id(arc.End)}");
                            L(arc.IsCounterClockwise ? "1" : "-1"); L("|~");
                        }
                        else
                        {
                            L("LIN"); L("1 0"); L($"{Id(segment.Start)} {Id(segment.End)}"); L("|~");
                        }
                    }
                }
                L("##~~"); L("#~KONT_END");
            }

            private int Id(Point2 point)
            {
                if (_pointIds.TryGetValue(point, out var id))
                    return id;
                _points.Add(point);
                id = _points.Count;
                _pointIds[point] = id;
                return id;
            }

            private void L(string value = "") => _sb.Append(value).Append("\r\n");
            private static string F(double value)
            {
                if (Math.Abs(value) < 0.00000000005)
                    value = 0;
                return value.ToString("0.0000000000", CultureInfo.InvariantCulture);
            }
            private static string V(Point2 point) => $"{F(point.X)} {F(point.Y)} 0.0000000000";
        }
    }

    /// <summary>Запись CP1251 без NuGet-зависимости: ASCII + русская кириллица.</summary>
    internal static class Cp1251
    {
        public static byte[] GetBytes(string value)
        {
            var bytes = new List<byte>(value.Length);
            foreach (var c in value)
            {
                if (c <= 0x7F) bytes.Add((byte)c);
                else if (c is >= 'А' and <= 'я') bytes.Add((byte)(c - 'А' + 0xC0));
                else if (c == 'Ё') bytes.Add(0xA8);
                else if (c == 'ё') bytes.Add(0xB8);
                else bytes.Add((byte)'?');
            }
            return bytes.ToArray();
        }
    }
}
