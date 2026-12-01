// Computes the road grade (%) under the viewed car.
//
// Trackmania world space is Y-up. Grade = rise / horizontal run * 100.
//  - Direction of travel (default): WorldVel.y / horizontal speed. Follows the road surface while the
//    wheels are on the ground and ignores the nose pitching under braking or on landing.
//  - Car pitch (fallback / when slow): the same ratio from the car's forward vector Dir.
// While airborne the last value is held, so jumps don't make the target spike.

namespace Grade
{
	float Raw = 0;        // instantaneous grade, %
	float Smoothed = 0;   // what gets sent, %
	bool HasCar = false;
	bool OnGround = false;

	void Update(float dtMs)
	{
		auto vis = VehicleState::ViewingPlayerState();
		HasCar = vis !is null;
		if (!HasCar) {
			OnGround = false;
			Raw = 0;
			Smoothed = 0;
			return;
		}

		OnGround = vis.IsGroundContact;
		if (!OnGround) {
			return; // hold the last value while airborne
		}

		float raw;
		if (!TryCompute(vis, raw)) {
			return;
		}
		Raw = raw;

		float tauMs = S_SmoothingSeconds * 1000.0f;
		float alpha = tauMs <= 0 ? 1.0f : dtMs / (tauMs + dtMs);
		Smoothed += (raw - Smoothed) * alpha;
	}

	bool TryCompute(CSceneVehicleVisState@ vis, float &out grade)
	{
		vec3 v = vis.WorldVel;
		float horizSpeed = Math::Sqrt(v.x * v.x + v.z * v.z);
		if (S_UseVelocity && horizSpeed * 3.6f >= S_MinSpeedKmh) {
			grade = ClampGrade(100.0f * v.y / horizSpeed);
			return true;
		}

		vec3 d = vis.Dir;
		float horiz = Math::Sqrt(d.x * d.x + d.z * d.z);
		if (horiz < 0.05f) {
			grade = 0;
			return false; // pointing (almost) straight up or down: loop or wall
		}
		grade = ClampGrade(100.0f * d.y / horiz);
		return true;
	}

	float ClampGrade(float g)
	{
		return Math::Clamp(g, -S_MaxGrade, S_MaxGrade);
	}
}
