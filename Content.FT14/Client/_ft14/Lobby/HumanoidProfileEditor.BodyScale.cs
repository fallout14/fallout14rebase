// #Cythisiax Added - Fallout14 height and weight sliders on the Appearance tab, as a partial of Wizden's editor.
// The values live in their own table on the server, not in the profile, so the editor asks for them per slot and
// sends them after Wizden's own save. Hooks in HumanoidProfileEditor.xaml.cs call into this.
using System.Numerics;
using Content.Client._ft14.BodyScale;
using Content.Shared._ft14.BodyScale;
using Content.Shared.Preferences;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Maths;

namespace Content.Client.Lobby.UI
{
    public sealed partial class HumanoidProfileEditor
    {
        private BoxContainer? _bodyHeightRow;
        private BoxContainer? _bodyWeightRow;
        private Slider? _bodyHeightSlider;
        private Slider? _bodyWeightSlider;
        private Label? _bodyHeightValue;
        private Label? _bodyWeightValue;

        // what the sliders show, and what the server has for this slot (null = species default, nothing saved)
        private Vector2 _bodyScale = Vector2.One;
        private Vector2? _bodyScaleSaved;
        private bool _bodyScaleTouched;
        private string? _bodyScaleSpecies;
        private int? _bodyScaleSlot;

        private F14BodyScalePreferenceSystem BodyScaleSystem => _entManager.System<F14BodyScalePreferenceSystem>();

        private F14BodyScalePrototype BodyScaleRange =>
            F14BodyScalePrototype.For(_prototypeManager, Profile?.Species ?? HumanoidCharacterProfile.DefaultSpecies);

        /// <summary>Puts the two rows under Spawn Priority on the Appearance tab.</summary>
        private void AddBodyScaleControls()
        {
            (_bodyHeightRow, _bodyHeightSlider, _bodyHeightValue) = BodyScaleRow("humanoid-profile-editor-body-height-label");
            (_bodyWeightRow, _bodyWeightSlider, _bodyWeightValue) = BodyScaleRow("humanoid-profile-editor-body-weight-label");

            _bodyHeightSlider.OnValueChanged += range => OnBodyScaleSlider(height: range.Value, width: null);
            _bodyWeightSlider.OnValueChanged += range => OnBodyScaleSlider(height: null, width: range.Value);

            if (SpawnPriorityButton.Parent is { Parent: { } list } row)
            {
                var index = row.GetPositionInParent();
                list.AddChild(_bodyHeightRow);
                _bodyHeightRow.SetPositionInParent(index + 1);
                list.AddChild(_bodyWeightRow);
                _bodyWeightRow.SetPositionInParent(index + 2);
            }

            BodyScaleSystem.Handler = OnBodyScaleState;
        }

        private static (BoxContainer, Slider, Label) BodyScaleRow(string labelKey)
        {
            var row = new BoxContainer { HorizontalExpand = true };
            var slider = new Slider
            {
                HorizontalExpand = true,
                MinSize = new Vector2(0, 0), // #Cythisiax Fixed - the 120px minimum pushed the slider past the box
                MaxWidth = 200,
                Margin = new Thickness(4, 0),
                VerticalAlignment = VAlignment.Center,
            };
            var value = new Label { MinSize = new Vector2(60, 0), Align = Label.AlignMode.Right };
            row.AddChild(new Label { Text = Loc.GetString(labelKey) });
            row.AddChild(slider);
            row.AddChild(value);
            return (row, slider, value);
        }

        /// <summary>A new or reset profile: show the species default until the server says what's saved.</summary>
        private void UpdateBodyScaleControls()
        {
            // #Cythisiax Fixed - a reload of the same slot and species kept resetting the size to the default, so the character looked resized; keep what the sliders hold
            if (Profile != null && _bodyScaleSlot == CharacterSlot && _bodyScaleSpecies == Profile.Species.Id && _bodyScaleTouched)
            {
                RefreshBodyScaleSliders();
                return;
            }

            _bodyScaleSlot = CharacterSlot;
            _bodyScaleSaved = null;
            _bodyScaleTouched = false;
            _bodyScaleSpecies = Profile?.Species.Id;
            _bodyScale = BodyScaleRange.Default;
            RefreshBodyScaleSliders();

            BodyScaleSystem.Handler = OnBodyScaleState;
            if (CharacterSlot is { } slot && Profile != null)
                BodyScaleSystem.Request(slot);
        }

        /// <summary>Reset button: forget unsaved slider moves, so the reload asks the server for the saved size.</summary>
        private void DiscardBodyScaleEdits()
        {
            _bodyScaleTouched = false;
        }

        private void OnBodyScaleState(BodyScaleStateEvent ev)
        {
            if (ev.Slot != _bodyScaleSlot || Profile == null)
                return;

            var range = BodyScaleRange;
            _bodyScaleSaved = ev.Saved ? range.Clamp(ev.Height, ev.Width) : null;
            if (!_bodyScaleTouched)
                _bodyScale = _bodyScaleSaved ?? range.Default;

            RefreshBodyScaleSliders();
            ApplyBodyScalePreview();
            SetDirty();
        }

        private void OnBodyScaleSlider(float? height, float? width)
        {
            if (Profile == null)
                return;

            var h = MathF.Round(height ?? _bodyScale.Y, 3);
            var w = MathF.Round(width ?? _bodyScale.X, 3);
            // #Cythisiax Fixed - keep the fork's height/width ratio limit: the slider just moved wins and drags the other along
            _bodyScale = BodyScaleRange.Clamp(h, w, heightLeads: height != null);
            _bodyHeightSlider?.SetValueWithoutEvent(_bodyScale.Y);
            _bodyWeightSlider?.SetValueWithoutEvent(_bodyScale.X);
            _bodyScaleTouched = true;
            UpdateBodyScaleReadout();
            ApplyBodyScalePreview();
            SetDirty();
        }

        /// <summary>
        /// Called whenever the preview is rebuilt. Sizes the preview dummy, and when the species changed, moves the
        /// sliders to the new species' range and default.
        /// </summary>
        private void ApplyBodyScalePreview()
        {
            if (Profile == null)
                return;

            var range = BodyScaleRange;
            if (_bodyScaleSpecies != Profile.Species.Id)
            {
                _bodyScaleSpecies = Profile.Species.Id;
                _bodyScale = range.Default;
                // a saved size from the old species has to be replaced, so the save sends the new one
                _bodyScaleTouched = _bodyScaleSaved != null;
                RefreshBodyScaleSliders();
            }

            if (range.Fixed
                || !_entManager.TryGetComponent<SpriteComponent>(SpriteView.PreviewDummy, out var sprite))
                return;

            _entManager.System<SpriteSystem>().SetScale((SpriteView.PreviewDummy, sprite), _bodyScale);
            SpriteView.InvalidateMeasure();
        }

        private void RefreshBodyScaleSliders()
        {
            if (_bodyHeightSlider == null || _bodyWeightSlider == null || _bodyHeightRow == null || _bodyWeightRow == null)
                return;

            var range = BodyScaleRange;
            var visible = Profile != null && !range.Fixed;
            _bodyHeightRow.Visible = visible;
            _bodyWeightRow.Visible = visible;

            _bodyHeightSlider.MinValue = range.MinHeight;
            _bodyHeightSlider.MaxValue = range.MaxHeight;
            _bodyHeightSlider.SetValueWithoutEvent(_bodyScale.Y);
            _bodyWeightSlider.MinValue = range.MinWidth;
            _bodyWeightSlider.MaxValue = range.MaxWidth;
            _bodyWeightSlider.SetValueWithoutEvent(_bodyScale.X);
            UpdateBodyScaleReadout();
        }

        private void UpdateBodyScaleReadout()
        {
            if (_bodyHeightValue == null || _bodyWeightValue == null)
                return;

            var range = BodyScaleRange;
            _bodyHeightValue.Text = Loc.GetString("humanoid-profile-editor-body-height-value",
                ("cm", (int) MathF.Round(range.HeightCm(_bodyScale.Y))));
            _bodyWeightValue.Text = Loc.GetString("humanoid-profile-editor-body-weight-value",
                ("kg", (int) MathF.Round(range.WeightKg(_bodyScale.Y, _bodyScale.X))));
        }

        /// <summary>True when the sliders hold something the server doesn't have yet.</summary>
        private bool BodyScalePending()
        {
            if (Profile == null || !_bodyScaleTouched || BodyScaleRange.Fixed)
                return false;

            var saved = _bodyScaleSaved ?? BodyScaleRange.Default;
            return _bodyScaleSaved == null || Vector2.Distance(saved, _bodyScale) > 0.0005f;
        }

        /// <summary>
        /// Called before Wizden's save. That save reloads the editor (SetProfile), which resets the sliders, so what
        /// they hold has to be taken first.
        /// </summary>
        private (int Slot, string Name, Vector2 Scale)? TakeBodyScaleSave()
        {
            if (!BodyScalePending() || CharacterSlot is not { } slot || Profile == null)
                return null;

            return (slot, Profile.Name, _bodyScale);
        }

        /// <summary>Called after Wizden's save, so the character's row is on its way to the database first.</summary>
        private void SendBodyScaleSave((int Slot, string Name, Vector2 Scale)? save)
        {
            if (save is not { } s)
                return;

            BodyScaleSystem.Save(s.Slot, s.Name, s.Scale.Y, s.Scale.X);

            // the reload already asked the server for this slot, and that answer (or one read before the server's
            // write lands) carries the old size. Keep showing the size just sent: marked touched, a stale answer can't
            // replace it on the sliders.
            if (_bodyScaleSlot != s.Slot)
                return;

            _bodyScale = s.Scale;
            _bodyScaleSaved = s.Scale;
            _bodyScaleTouched = true;
            RefreshBodyScaleSliders();
            ApplyBodyScalePreview();
        }
    }
}
