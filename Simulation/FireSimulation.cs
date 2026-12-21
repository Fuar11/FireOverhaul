using System.Text.Json;
using Il2CppAK;
using FireOverhaul.Enums;
using FireOverhaul.Utilities;
using FireState = FireOverhaul.Enums.FireState;

namespace FireOverhaul.Simulation
{
    public class FireSimulation
    {

        public FireType type;
        public FireState state;

        public List<FireFuelItem> fuelPool = new List<FireFuelItem>();

        public float ambientTemperature;
        public float totalRadiantTemperature;
        public float totalFireTemperature;
        public float cookingSlotTemperature;
        public float forgeTemperature;
        private float corePower;
        public float totalRadiantPower;
        public float flamePower;
        public float coalsPower;
        private float coalsPotentialPower; //what the coals would give at full air: the size of the bed, not how hard it's burning; decides Coals vs Embers
        public float emberPower;
        public float totalCoalFuelPower; //total power of all coal burning in any state
        public float totalUnweightedPower;
        public float totalFuelEnergy; 
        private int unlitFuelCount; //amount of fuel not currently combusting
        public float burnRateMult; //multiplier for burn rate of all fuel calculated based on the temperature
        public float innerRadius;
        public float outerRadius;

        //charcoal

        public float charcoalAmount;

        //wind
        public bool windAffected;

        //airflow
        public float airflowControl = 1f;

        public float airflowMin = 0.25f; //recalculated every step from how tightly the fuel can be packed

        //fire shaping: a bigger pile can be packed tighter, which lowers the minimum airflow
        private float airflowMinLoose = 0.25f; //minimum airflow for a small fire (PACKING_MASS_LOOSE or less)
        private float airflowMinTight = 0.25f; //minimum airflow for a big pile (PACKING_MASS_TIGHT or more)

        //blow on fire

        public float blowHeat = 0f; // °C the breath adds on top of the core, only ever read through effectiveTemperature

        public float blowHeatFactor = 0f; // breath airflow boost: airflow is multiplied by (1 + this), fades back to 0 after a blow

        public float effectiveTemperature => totalFireTemperature + blowHeat; 

        public float heatConcentrationFactor = 1f;
        public float airflow => GetAirflow(airflowControl);

        //scene load

        public float timeAtLastSave;
        public bool checkTimePass;
        public bool checkAmbientTemp;

        //fire audio

        public float currentVolume;
        private const float AUDIO_BLEND_TIME = 1.5f; // real seconds

        //fire lighting

        public float targetBrightness;
        public float currentBrightness;

        //power
        public const float BASELINE_POWER = 10000f; // watts
        public const float BASELINE_INTERNAL_TEMP = 700f;  // degrees
        public const float FORGE_TEMPERATURE = 1200f;
        public const float MAX_COAL_FIRE_TEMP = 1350f;
        public const float MAX_WOOD_FIRE_TEMP = 1100f;

        public const float FORGE_MIN_ENERGY_HEAT_CONCENTRATION_THRESHOLD = 5_000_000f; //joules 
        public const float FORGE_MAX_ENERGY_HEAT_CONCENTRATION_THRESHOLD = 30_000_000f; //joules

        //temperature change constants
        public const float TEMP_HEAT_TIME_CONSTANT = 30f;  // game seconds
        public const float TEMP_COOL_TIME_CONSTANT = 240f;
        public const float TEMP_WIND_AFFECT_AMOUNT = 300f; // °C, a high value to make high wind still punishing
        public const float FORGE_HEAT_TIME_CONSTANT = 120f; //for balance, heating up the forge doesn't take too long
        public const float FORGE_COOL_TIME_CONSTANT = 1000f; //but cooling down takes much longer

        public const float EXT_HEAT_TIME_CONSTANT = 60f;   // game seconds
        public const float EXT_COOL_TIME_CONSTANT = 300f;

        public const float COOK_HEAT_TIME_CONSTANT = 120f; // game seconds
        public const float COOK_COOL_TIME_CONSTANT = 480f;
        public const float PACKING_MASS_LOOSE = 1f; // amount of remaining fuel in kg at or below which the fire can't be shaped at all
        public const float PACKING_MASS_TIGHT = 5f; // amount of remaining fuel in kg at or above which the fire is packed as tight as it gets
        public const float BLOW_AIRFLOW_BOOST = 0.5f;  // a full breath multiplies airflow by 1.5
        public const float BLOW_FADE_TIME_CONSTANT = 7f;  // game seconds for the increased airflow from blowing to die out
        public const float BLOW_HEAT_TIME_CONSTANT = 10f; // game seconds for the glow to follow the increased airflow, up and down

        //output heat
        public const float MAX_RADIANT_HEAT = 80f;     // °C, vanilla max
        public const float RADIANCE_POWER_SCALE = 3000f; // watts of radiant power

        //state controls, in watts

        public const float RAGING_ENTER = 9000f, RAGING_EXIT = 7500f;
        public const float STEADY_ENTER = 2500f, STEADY_EXIT = 2000f;
        public const float DWINDLE_ENTER = 300f, DWINDLE_EXIT = 200f;
        public const float COALS_ENTER_EXIT = 150f;

        public const float HOT_CORE_MIN = 200f; //minimum temperature the fire can be before going out completely if no other fuel is combusting/embers and unburnt fuel is still on the fire
        public const float COOKING_HEAT_TRANSFER_FACTOR = 0.4f; //fraction of the core internal temperature that transitions into the cooking slots
        public const float FORGE_HEAT_TRANSFER_FACTOR = 0.95f; //fraction of core internal temperature that transitions into the forge
        public FireSimulation(FireType type)
        {
            this.type = type;
            SetAirflowMinimum();
            SetHeatConcentration();
        }

        //step

        public void Step(float dt)
        {

            corePower = 0;
            totalRadiantPower = 0;
            totalUnweightedPower = 0;
            totalCoalFuelPower = 0;

            totalFuelEnergy = 0;

            flamePower = 0;
            coalsPower = 0;
            coalsPotentialPower = 0;
            emberPower = 0;
            unlitFuelCount = 0;



            burnRateMult = Mathf.Clamp(Mathf.Pow(Mathf.Max(0f, totalFireTemperature) / BASELINE_INTERNAL_TEMP, 0.4f), 0.5f, 1.5f);

            float breathMultiplier = 1f + blowHeatFactor;
            float boostedCorePower = 0f;

            UpdateAirflowMinimum(); //before the fuel loop, the fuel reads airflow inside it

            foreach (FireFuelItem fuel in fuelPool)
            {

               
                fuel.UpdateStats(this, dt);
                

                int coalsWeight = fuel.state == FireFuelItemState.Coals ? fuel.coalsWeightFactor : 1;
                float weightedAmount = fuel.currentPowerOutput * coalsWeight;

                totalUnweightedPower += fuel.currentPowerOutput;
                corePower += weightedAmount - fuel.heatDrainPower;
                boostedCorePower += weightedAmount * Mathf.Pow(breathMultiplier, fuel.GetAirflowExponent()) - fuel.heatDrainPower;
                totalRadiantPower += fuel.GetRadiantPower();


                if (fuel.type == FuelType.Coal) totalCoalFuelPower += fuel.currentPowerOutput;

                switch (fuel.state)
                {
                    case Enums.FireFuelItemState.Burning:
                        flamePower += fuel.currentPowerOutput;
                        totalFuelEnergy += fuel.remainingEnergy;
                        break;
                    case Enums.FireFuelItemState.Coals:
                        coalsPower += fuel.currentPowerOutput;
                        coalsPotentialPower += fuel.currentPowerOutput / Mathf.Pow(airflow, fuel.GetAirflowExponent()); //undo the airflow factor, airflow is never below the stove's minimum so this can't divide by 0
                        totalFuelEnergy += fuel.remainingEnergy;
                        break;
                    case Enums.FireFuelItemState.Embers:
                        emberPower += fuel.currentPowerOutput;
                        totalFuelEnergy += fuel.remainingEnergy;
                        break;
                    case Enums.FireFuelItemState.Heating:
                    case Enums.FireFuelItemState.Cold:
                        unlitFuelCount++;
                        break;
                    case Enums.FireFuelItemState.Ash:
                        charcoalAmount += fuel.GetCharcoalProduced();
                        break;
                }
            }

            corePower = Mathf.Max(corePower, 0f); //power can't be negative
            boostedCorePower = Mathf.Max(boostedCorePower, 0f);

            fuelPool.RemoveAll(f => f.state == Enums.FireFuelItemState.Ash);

            //core internal temperature
            float targetTemp = CalculateCoreTemperature(corePower);

            //blowing on the fire, the glow is how much hotter the fire would run with the increased airflow, it follows the blow and dies with it
            float blowHeatTarget = Mathf.Max(0f, CalculateCoreTemperature(boostedCorePower) - targetTemp);
            blowHeat = CalculateSmoothing(blowHeat, blowHeatTarget, BLOW_HEAT_TIME_CONSTANT, dt);
            blowHeatFactor = CalculateSmoothing(blowHeatFactor, 0f, BLOW_FADE_TIME_CONSTANT, dt);

            float windDependentCoolingConstant = windAffected ? TEMP_COOL_TIME_CONSTANT - 30f : TEMP_COOL_TIME_CONSTANT;

            float timeConstant = targetTemp > totalFireTemperature
                ? TEMP_HEAT_TIME_CONSTANT
                : windDependentCoolingConstant;

            totalFireTemperature = CalculateSmoothing(totalFireTemperature, targetTemp, timeConstant, dt);

            //cooking slot temperature
            float targetCookingTemp = Mathf.Lerp(ambientTemperature, totalFireTemperature, COOKING_HEAT_TRANSFER_FACTOR);

            float cookTimeConstant = targetCookingTemp > cookingSlotTemperature
               ? COOK_HEAT_TIME_CONSTANT
               : COOK_COOL_TIME_CONSTANT;

            cookingSlotTemperature = CalculateSmoothing(cookingSlotTemperature, targetCookingTemp, cookTimeConstant, dt);

            //forge temperature
            float targetForgeTemp = Mathf.Lerp(ambientTemperature, totalFireTemperature, FORGE_HEAT_TRANSFER_FACTOR);

            float forgeTimeConstant = targetForgeTemp > forgeTemperature ? FORGE_HEAT_TIME_CONSTANT : FORGE_COOL_TIME_CONSTANT;

            forgeTemperature = CalculateSmoothing(forgeTemperature, targetForgeTemp, forgeTimeConstant, dt);

            //radiant temperature
            float targetTempExt = CalculateRadiantTemperature();

            float extTimeConstant = targetTempExt > totalRadiantTemperature
               ? EXT_HEAT_TIME_CONSTANT
               : EXT_COOL_TIME_CONSTANT;

            totalRadiantTemperature = CalculateSmoothing(totalRadiantTemperature, targetTempExt, extTimeConstant, dt);

            SetInnerAndOuterRadius();

            if (state != FireState.Starting && state != FireState.None)
            {
                state = SetState();
            }

            //Main.Logger.Log($"core {totalFireTemperature:0} | power {corePower:0} | coalShare {coalShareDebug:0.00} | limit {ambientTemperature + riselimitDebug:0}", ComplexLogger.FlaggedLoggingLevel.Debug);
        }

        //state

        private FireState SetState()
        {

            FireState fireState = FireState.None;

            bool wasRaging = state == FireState.Raging;
            bool wasSteadyOrGreater = state == FireState.Steady || wasRaging;
            bool wasFlaming = wasSteadyOrGreater || state == FireState.Dwindling;



            if (flamePower >= RAGING_ENTER || (wasRaging && flamePower >= RAGING_EXIT))
                return FireState.Raging;

            if (flamePower >= STEADY_ENTER || (wasSteadyOrGreater && flamePower >= STEADY_EXIT))
                return FireState.Steady;

            if (flamePower >= DWINDLE_ENTER || (wasFlaming && flamePower >= DWINDLE_EXIT))
                return FireState.Dwindling;

            if (coalsPotentialPower >= COALS_ENTER_EXIT) //bed size, so shutting the airflow doesn't make the fire read as Embers sooner
            {
                return FireState.Coals;
            }

            if(flamePower > 0) return FireState.Dwindling;

            if (coalsPower + emberPower > 0f){
                if(airflowControl != 1) airflowControl = 1;
                return FireState.Embers;
            }
            if (unlitFuelCount > 0 && totalFireTemperature >= HOT_CORE_MIN)
            {
                return FireState.Embers;
            }

            return fireState;
        }


        //fuel methods
        public void AddFuelItem(FireFuelItem item)
        {
            //Main.Logger.Log($"Adding fuel item {item.name}", ComplexLogger.FlaggedLoggingLevel.Debug);
            fuelPool.Add(item);
        }

        public void RemoveFuelItem(FireFuelItem item)
        {
            //Main.Logger.Log($"Removing fuel item {item.name}", ComplexLogger.FlaggedLoggingLevel.Debug);
            fuelPool.Remove(item);
        }

        //temperature methods
        private float CalculateCoreTemperature(float power)
        {
            float coalFactor = totalUnweightedPower > 0f ? totalCoalFuelPower / totalUnweightedPower : 0f;
            //coalShareDebug = coalFactor;
            float temperatureGainLimit = Mathf.Lerp(MAX_WOOD_FIRE_TEMP, MAX_COAL_FIRE_TEMP, coalFactor);
            //riselimitDebug = riseLimit;

            float heatConcentrationAmt = type == FireType.Forge ? GetForgeHeatConcentration() : heatConcentrationFactor;

            float temperatureGain = BASELINE_INTERNAL_TEMP * Mathf.Pow(power * heatConcentrationAmt / BASELINE_POWER, 0.35f);
            float windTemperatureLoss = windAffected ? TEMP_WIND_AFFECT_AMOUNT : 0f;
            return Mathf.Clamp(ambientTemperature + Mathf.Min(temperatureGain, temperatureGainLimit) - windTemperatureLoss, ambientTemperature, Mathf.Infinity);
        }

        public float CalculateRadiantTemperature()
        {
            return MAX_RADIANT_HEAT * (1f - Mathf.Exp(-totalRadiantPower / RADIANCE_POWER_SCALE));
        }

        private float CalculateSmoothing(float main, float target, float timeConstant, float dt)
        {
            float k = 1f - Mathf.Exp(-dt / timeConstant);

            return Mathf.Lerp(main, target, k);
        }

        private void SetInnerAndOuterRadius()
        {
            float heatScale = totalRadiantTemperature / MAX_RADIANT_HEAT;
            innerRadius = Mathf.Lerp(0.5f, 3f, heatScale);
            outerRadius = Mathf.Lerp(2f, 8f, heatScale);
        }

        //cooking

        public float CalculateCookSpeed(CookType type)
        {

            float min; //minimum cooking slot temperature for given type to cook
            float avg = 260f; //temperature for given food to cook at average rate
            float cap = 450f; //temperature for given food to cook at maximum rate

            float k;
            float rate;

            float minRateAmt = 0.25f;
            float avgRateAmt = 1f;
            float capRateAmt = 2f;

            min = GetCookMinTemp(type);

            if (type == CookType.Snow) //is snow
            {
                minRateAmt = 0.0104f; //at minimum temp it takes 2 full days for 1L of snow to melt
                avgRateAmt = 2f; //at average temp it takes 15 minutes to melt
                capRateAmt = 5f; //at cap temp it takes 5 minutes to melt
            }
            else if (type == CookType.Water) //is water boiling
            {
                avgRateAmt = 2f;
                capRateAmt = 3f;
            }


            if (cookingSlotTemperature > avg)
            {
                k = Mathf.InverseLerp(avg, cap, cookingSlotTemperature);
                rate = Mathf.Lerp(avgRateAmt, capRateAmt, k);
            }
            else
            {
                k = Mathf.InverseLerp(min, avg, cookingSlotTemperature);
                rate = Mathf.Lerp(minRateAmt, avgRateAmt, k);
            }

            return rate;
        }

        public static float GetCookMinTemp(CookType type)
        {
            if (type == CookType.Snow || type == CookType.None) //is snow or can add snow
            {
                return 1f;

            }
            else if (type == CookType.Water) //is water boiling
            {
                return 115f;
            }
            else return 100f;
        }

        //other methods

        //only a low fire can be blown on, a strong fire has to get its heat from fuel
        public bool CanBlow() => state == FireState.Dwindling || state == FireState.Coals || state == FireState.Embers;

        public void BlowOnFire()
        {
            if (!CanBlow()) return;

            blowHeatFactor = BLOW_AIRFLOW_BOOST;

        }

        public float GetAirflow(float control) => Mathf.Lerp(airflowMin, 1f, control);
        
        public void UpdateAirflow(float value)
        {
            airflowControl = value;
        }

        private void SetAirflowMinimum()
        {
            if (type == FireType.Campfire) { airflowMinLoose = 0.7f; airflowMinTight = 0.4f; }
            else if (type == FireType.FireBarrel || type == FireType.Fireplace || type == FireType.RimGrill) { airflowMinLoose = 0.5f; airflowMinTight = 0.35f; }
            else if (type == FireType.WoodStove || type == FireType.Forge) { airflowMinLoose = 0.2f; airflowMinTight = 0.2f; } //mechanical damper, independent of the pile
            else { airflowMinLoose = 0.35f; airflowMinTight = 0.35f; }

            airflowMin = airflowMinLoose;
        }

        //the more fuel is left on the fire, the tighter it can be packed to starve it of air. As the fuel burns down it opens up again and lets in more air
        private void UpdateAirflowMinimum()
        {
            if (airflowMinLoose == airflowMinTight)
            {
                airflowMin = airflowMinLoose;
                return;
            }

            float remainingMass = 0f;
            foreach (FireFuelItem fuel in fuelPool)
            {
                if (fuel.state != FireFuelItemState.Ash) remainingMass += fuel.remainingMass;
            }

            float packing = Mathf.InverseLerp(PACKING_MASS_LOOSE, PACKING_MASS_TIGHT, remainingMass);
            airflowMin = Mathf.Lerp(airflowMinLoose, airflowMinTight, packing);
        }

        private void SetHeatConcentration()
        {

            if (type == FireType.Campfire) heatConcentrationFactor = 1f; //1 for one
            else if (type == FireType.FireBarrel || type == FireType.Fireplace || type == FireType.RimGrill) heatConcentrationFactor = 1f;
            else if (type == FireType.WoodStove) heatConcentrationFactor = 1.2f;
            else if (type == FireType.Forge) heatConcentrationFactor = 6f; //maximum heat concentration factor for the forge
            else heatConcentrationFactor = 1f;

        }

        private float GetForgeHeatConcentration()
        {
            float p = Mathf.InverseLerp(FORGE_MIN_ENERGY_HEAT_CONCENTRATION_THRESHOLD, FORGE_MAX_ENERGY_HEAT_CONCENTRATION_THRESHOLD, totalFuelEnergy);

            return Mathf.Lerp(1f, heatConcentrationFactor, p);
        }

        public bool CanTakeTorch()
        {
            foreach (FireFuelItem fuel in fuelPool)
            {
                if (fuel.type == Enums.FuelType.Stick && fuel.burnAmount <= 0.1f)
                {
                    return true;
                }
            }

            return false;
        }

        public void TakeTorch()
        {
            Main.Logger.Log("Attempting to take torch.", ComplexLogger.FlaggedLoggingLevel.Debug);

            foreach (FireFuelItem fuel in fuelPool)
            {
                if (fuel.type == Enums.FuelType.Stick && fuel.burnAmount <= 0.1f)
                {
                    RemoveFuelItem(fuel);
                    return;
                }
            }
        }

        public int GetCharcoal()
        {

            float charcoal = charcoalAmount;

            foreach (FireFuelItem fuel in fuelPool)
            {
                charcoal += fuel.GetCharcoalProduced();
            }

            return Mathf.FloorToInt(charcoal / 0.1f);

        }

        private static bool IsRemovableFuel(FireFuelItem fuel)
        {
            return fuel.burnAmount < 0.07f && fuel.type != FuelType.Paper && fuel.type != FuelType.Book && fuel.type != FuelType.Organic && fuel.type != FuelType.Cloth;
        }

        public bool HasRemovableFuel() => fuelPool.Any(IsRemovableFuel);

        public void RemoveUnburntFuel()
        {
            List<FireFuelItem> unburntFuel = fuelPool.Where(IsRemovableFuel).ToList();

            foreach(FireFuelItem fuel in unburntFuel)
            {
                GameManager.GetPlayerManagerComponent().InstantiateItemInPlayerInventory(fuel.gearName);
                RemoveFuelItem(fuel);
            }
        }

        public void CustomFireAudio(Fire fire)
        {            
            float audioPower = 0f;

            if(state == FireState.Raging) audioPower = 1f;
            if(state == FireState.Steady) audioPower = 0.75f;
            if(state == FireState.Dwindling) audioPower = 0.3f;
            if(state == FireState.Coals) audioPower = 0.2f;
            if(state == FireState.Embers) audioPower = 0.1f;

            currentVolume = CalculateSmoothing(currentVolume, audioPower, AUDIO_BLEND_TIME, Time.deltaTime);
            
            if (fire.m_FireLoop == 0) fire.PlayFireLoop(currentVolume * 100f);
            else GameAudioManager.SetRTPCValue(GAME_PARAMETERS.FIREBLENDSTATE, currentVolume * 100f, fire.gameObject);

        }

        public void CustomFireBrightness()
        {
            currentBrightness = CalculateSmoothing(currentBrightness, targetBrightness, 1.5f, Time.deltaTime);  
        }

        public FireSimulation Clone()
        {
            FireSimulation clone = (FireSimulation)this.MemberwiseClone();

            List<FireFuelItem> clonedList = new List<FireFuelItem>();

            foreach (FireFuelItem fuel in fuelPool)
            {
                clonedList.Add(fuel.Clone());
            }

            clone.fuelPool = clonedList;

            return clone;
        }

        public void Serialize(string guid)
        {

            if (String.IsNullOrEmpty(guid))
            {
                Main.Logger.Log("Cannot save fire on empty guid!", ComplexLogger.FlaggedLoggingLevel.Error);
                return;
            }

            FireSimulationSaveDataProxy sdp = new FireSimulationSaveDataProxy();
            List<FireFuelItemSaveDataProxy> fuelPoolSdp = new List<FireFuelItemSaveDataProxy>();

            foreach(FireFuelItem i in fuelPool)
            {
                FireFuelItemSaveDataProxy fuelItemSdp = new FireFuelItemSaveDataProxy();
                fuelItemSdp.gearName = i.gearName;
                fuelItemSdp.state = i.state;
                fuelItemSdp.burnAmount = i.burnAmount;
                fuelItemSdp.preheatEnergyRemaining = i.preheatEnergyRemaining;
                fuelItemSdp.ignitionProgress = i.ignitionProgress;
                fuelItemSdp.remainingEnergy = i.remainingEnergy;

                fuelPoolSdp.Add(fuelItemSdp);
            }

            sdp.fuelPool = fuelPoolSdp;
            sdp.airflowControl = airflowControl;
            sdp.cookingSlotTemperature = cookingSlotTemperature;
            sdp.forgeTemperature = forgeTemperature;
            sdp.totalFireTemperature = totalFireTemperature;
            sdp.totalRadiantTemperature = totalRadiantTemperature;
            sdp.charcoalAmount = charcoalAmount;
            sdp.timeAtSave = GameManager.GetTimeOfDayComponent().GetHoursPlayedNotPaused();

            sdp.state = state;

            string data = JsonSerializer.Serialize(sdp);

            SaveSystem.AddFire(guid, data);
        }

        public void Deserialize(string guid)
        {
            
            if (String.IsNullOrEmpty(guid))
            {
                Main.Logger.Log("Cannot load fire on empty guid!", ComplexLogger.FlaggedLoggingLevel.Error);
                return;
            }

            string data = SaveSystem.LoadFire(guid);

            if (String.IsNullOrEmpty(data))
            {
                Main.Logger.Log($"No data saved for {guid}", ComplexLogger.FlaggedLoggingLevel.Debug);
                return;
            }

            FireSimulationSaveDataProxy? ldp = JsonSerializer.Deserialize<FireSimulationSaveDataProxy>(data);

            if(ldp == null)
            {
                Main.Logger.Log($"Failed to load fire data for {guid}", ComplexLogger.FlaggedLoggingLevel.Error);
                return;
            }

            fuelPool.Clear();
            foreach(FireFuelItemSaveDataProxy i in ldp.fuelPool)
            {

                FireFuelItem fuel = FuelItems.GetFuelItemInstance(i.gearName);    
                if(fuel == null) continue;            
                fuel.burnAmount = i.burnAmount;
                fuel.state = i.state;
                fuel.preheatEnergyRemaining = i.preheatEnergyRemaining;
                fuel.ignitionProgress = i.ignitionProgress;
                fuel.remainingEnergy = i.remainingEnergy;

                fuelPool.Add(fuel);
            }

            state = ldp.state;
            totalFireTemperature = ldp.totalFireTemperature;
            totalRadiantTemperature = ldp.totalRadiantTemperature;
            forgeTemperature = ldp.forgeTemperature;
            cookingSlotTemperature = ldp.cookingSlotTemperature;
            airflowControl = ldp.airflowControl;
            charcoalAmount = ldp.charcoalAmount;

            timeAtLastSave = ldp.timeAtSave;
            checkTimePass = true;
            checkAmbientTemp = false;

        }

    }
}