using W = System.Windows;
using M = System.Windows.Media;
using V = System.Windows.Media.Media3D;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private sealed partial class WpfLibraryCanvas
    {
        // Live retained WPF drawings supply the texture, including animated rim brushes.
        // Moving the drawings between these two parents does not decode or redraw a cover.
        private sealed class CardPerspective
        {
            private readonly WpfLibraryCanvas owner;
            private double renderScale;
            private readonly M.ContainerVisual source = new();
            private readonly V.Viewport3DVisual viewport = new();
            private readonly M.VisualBrush texture = new()
            {
                ViewboxUnits = M.BrushMappingMode.Absolute, Stretch = M.Stretch.Fill,
                AutoLayoutContent = false
            };
            private readonly V.MatrixTransform3D rotation = new();
            private readonly V.GeometryModel3D model;
            private W.Rect card;
            private double distance;
            internal bool Active => texture.Visual is not null;

            internal CardPerspective(WpfLibraryCanvas owner)
            {
                this.owner = owner;
                model = new V.GeometryModel3D { Material = new V.DiffuseMaterial(texture), Transform = rotation };
                var ambient = new V.AmbientLight(M.Colors.White);
                ambient.Freeze();
                viewport.Children.Add(new V.ModelVisual3D { Content = ambient });
                viewport.Children.Add(new V.ModelVisual3D { Content = model });
                M.RenderOptions.SetBitmapScalingMode(texture, M.BitmapScalingMode.Linear);
                // A change of camera angle alone does not change the source texture.
                // Live rim brushes still invalidate it when their material actually moves.
                M.RenderOptions.SetCachingHint(texture, M.CachingHint.Cache);
                M.RenderOptions.SetCacheInvalidationThresholdMinimum(texture, .75);
                M.RenderOptions.SetCacheInvalidationThresholdMaximum(texture, 1.35);
            }

            internal void Show(CardVisual layer, double yaw, double pitch)
            {
                if (card != layer.LocalBounds) SetBounds(layer.LocalBounds);
                // The one content drawing and every rim share the same projected plane.
                bool animated = owner.rims.TryGetValue(layer.Index, out var rims) &&
                    (rims.Normal?.Animated == true || rims.Hover?.Animated == true);
                double faceScale = animated ? owner.Scale : 0;
                if (renderScale != faceScale)
                {
                    renderScale = faceScale;
                    var cache = animated ? new M.BitmapCache(1) : null;
                    cache?.Freeze();
                    layer.Body.CacheMode = cache;
                }
                if (!Active)
                {
                    // Cover, name and tags use a retained texture. A ticking border or
                    // fading shadow can be composited without repainting those contents.
                    MoveChildren(layer, source);
                    texture.Visual = source;
                    layer.Children.Add(viewport);
                }
                var matrix = V.Matrix3D.Identity;
                matrix.Rotate(new V.Quaternion(new V.Vector3D(1, 0, 0), pitch));
                matrix.Rotate(new V.Quaternion(new V.Vector3D(0, 1, 0), yaw));
                if (matrix != rotation.Matrix) rotation.Matrix = matrix;
            }

            private void SetBounds(W.Rect bounds)
            {
                card = bounds;
                var region = bounds;
                region.Inflate(LibraryCardHover.ShadowSides, LibraryCardHover.ShadowBelow);
                distance = Math.Max(bounds.Width, bounds.Height) * LibraryCardHover.CameraDistanceFactor;
                double halfWidth = region.Width / 2, halfHeight = region.Height / 2;
                var mesh = new V.MeshGeometry3D
                {
                    Positions = new V.Point3DCollection
                    {
                        new(-halfWidth, halfHeight, 0), new(-halfWidth, -halfHeight, 0),
                        new(halfWidth, -halfHeight, 0), new(halfWidth, halfHeight, 0)
                    },
                    TextureCoordinates = new M.PointCollection { new(0,0), new(0,1), new(1,1), new(1,0) },
                    TriangleIndices = new M.Int32Collection { 0,1,2,0,2,3 }
                };
                mesh.Freeze();
                model.Geometry = mesh;
                texture.Viewbox = region;
                // A larger viewport than the texture also admits its projected corners.
                var window = region;
                double padding = Math.Max(bounds.Width, bounds.Height) * .06;
                window.Inflate(padding, padding);
                viewport.Viewport = window;
                var camera = new V.PerspectiveCamera(new(0,0,distance),new(0,0,-1),new(0,1,0),
                    2 * Math.Atan(window.Width / (2 * distance)) * 180 / Math.PI);
                camera.Freeze();
                viewport.Camera = camera;
            }

            private static void MoveChildren(M.ContainerVisual from, M.ContainerVisual to)
            {
                while (from.Children.Count != 0)
                {
                    var child = from.Children[0];
                    from.Children.RemoveAt(0);
                    to.Children.Add(child);
                }
            }

            internal void Hide(CardVisual layer)
            {
                if (!Active) return;
                layer.Children.Remove(viewport);
                texture.Visual = null;
                MoveChildren(source, layer);
                layer.Body.CacheMode = null;
                renderScale = 0;
            }

            private W.Point Center => new(card.X + card.Width / 2, card.Y + card.Height / 2);

            internal W.Point Project(W.Point point)
            {
                var center = Center;
                var world = rotation.Matrix.Transform(new V.Point3D(point.X-center.X, center.Y-point.Y, 0));
                var scale = distance / (distance-world.Z);
                return new(center.X+world.X*scale, center.Y-world.Y*scale);
            }

            internal W.Point Unproject(W.Point point)
            {
                var center = Center;
                var m = rotation.Matrix;
                // Intersect the camera ray with the rotated card's plane. The first
                // two rows of its rigid transform are its horizontal and vertical axes.
                double x = point.X-center.X, y = center.Y-point.Y;
                double t = distance*m.M33 / (distance*m.M33-x*m.M31-y*m.M32);
                double z = distance*(1-t);
                return new(center.X+t*x*m.M11+t*y*m.M12+z*m.M13,
                    center.Y-t*x*m.M21-t*y*m.M22-z*m.M23);
            }
        }

        private static W.Point ProjectCardPoint(CardVisual layer,W.Point point)
        {
            point-=layer.ViewOffset;
            return layer.Motion.Transform(layer.Perspective is { Active:true } plane ? plane.Project(point) : point)+layer.ViewOffset;
        }
    }
}
