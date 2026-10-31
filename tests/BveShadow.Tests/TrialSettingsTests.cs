using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using BveShadow.Core;
using Xunit;

namespace BveShadow.Tests
{
    public class TrialSettingsTests
    {
        [Fact]
        public void CatalogKeysAndEveryChoiceParseWithoutWarnings()
        {
            Assert.Equal(TrialSettingsCatalog.Items.Length, TrialSettingsCatalog.Items.Select(x => x.Key).Distinct().Count());
            foreach (TrialSetting item in TrialSettingsCatalog.Items) {
                var model = new TrialSettingsModel(new[] {"IniVersion = 2"}, (k,v) => { });
                Assert.NotNull(model.Get(item));
                foreach (string choice in item.Labels ?? new[] {model.Get(item)}) {
                    var callbacks = new List<string>();
                    model = new TrialSettingsModel(new[] {"IniVersion = 2"}, (k,v) => callbacks.Add(k+"="+v));
                    model.Set(item, choice);
                    Assert.Single(callbacks);
                    var warnings = new List<string>();
                    ShadowSettings.Parse(new[] {"IniVersion = 2",callbacks[0]}, warnings);
                    Assert.Empty(warnings);
                }
            }
        }
        [Fact]
        public void InvalidNumberDoesNotChangeModelOrQueue()
        {
            int count = 0;
            var model = new TrialSettingsModel(new[]{"Strength=0.7"},(k,v)=>count++);
            Assert.Throws<ArgumentException>(()=>model.Set(Find("Strength"), "invalid"));
            Assert.Equal(0.7f, model.Settings.Strength);
            Assert.Equal(0,count);
        }
        [Theory]
        [InlineData("NaN")]
        [InlineData("Infinity")]
        [InlineData("-Infinity")]
        public void NonFiniteNumbersAreRejected(string text)
        {
            var model = new TrialSettingsModel(new string[0],(k,v)=>throw new Exception("must not queue"));
            Assert.Throws<ArgumentException>(()=>model.Set(Find("Strength"),text));
        }
        [Fact]
        public void ExistingInvalidIniDoesNotPreventEditingUnrelatedValidSetting()
        {
            string actual = null;
            var model = new TrialSettingsModel(new[]{"unknown=9"},(k,v)=>actual=v);
            model.Set(Find("Strength"),"0.5");
            Assert.Equal("0.5",actual);
        }
        [Fact]
        public void WeatherDoesNotApplyItsMultiplierTwice()
        {
            string actual = null;
            var model = new TrialSettingsModel(new[]{"Weather=clear","Temperature=6500","AmbientOcclusion=2"},(k,v)=>actual=v);
            Assert.Equal("6500",model.Get(Find("Temperature")));
            model.Set(Find("Temperature"),"6500");
            Assert.Equal("6500",actual);
            Assert.Equal(ShadowSettings.Parse(new[]{"Weather=clear","Temperature=6500"},null).Temperature,model.Settings.Temperature);
        }
        [Fact]
        public void QualityCanBeChangedThenFineTuned()
        {
            var model = new TrialSettingsModel(new[]{"Cascades=20,60,200"},(k,v)=>{});
            model.Set(Find("Quality"),"最高");
            model.Set(Find("Strength"),"0.4");
            Assert.Equal("ultra",model.Settings.Quality);
            Assert.Equal(0.4f,model.Settings.Strength);
        }
        [Fact]
        public void PropertyDescriptorsUseJapaneseLabelsAndChoices()
        {
            var model = new TrialSettingsModel(new string[0],(k,v)=>{});
            PropertyDescriptor p = model.GetProperties()["Weather"];
            Assert.Equal("天候",p.DisplayName);
            Assert.True(p.Converter.GetStandardValuesExclusive());
            p.SetValue(model,"曇天");
            Assert.Equal(WeatherKind.Overcast,model.Settings.Weather);
        }
        [Fact]
        public void TrialCatalogCannotMoveTrainOrWriteDiagnostics()
        {
            foreach(string key in new[]{"JumpTo","AutoRunSpeed","SequenceFrames","AutoCapture","TraceFrames","Bypass"})
                Assert.DoesNotContain(TrialSettingsCatalog.Items,x=>x.Key==key);
        }
        private static TrialSetting Find(string key)=>TrialSettingsCatalog.Items.Single(x=>x.Key==key);
    }
}
