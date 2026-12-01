// TmZwift Grade: sends the in-game road grade to the TmZwift app, which uses it to set the
// trainer's ERG target. See README.md in this folder.

void Main()
{
	uint64 lastNoCar = 0;
	while (true) {
		if (!S_Enabled) {
			Link::Close();
			sleep(500);
			continue;
		}

		if (Link::Current != Link::State::Connected) {
			if (!Link::Connect()) {
				sleep(2000); // app not running yet; retry quietly
			}
			continue;
		}

		if (Grade::HasCar) {
			Link::SendLine("grade " + Text::Format("%.2f", double(Grade::Smoothed)));
		} else if (Time::Now - lastNoCar >= 1000) {
			Link::SendLine("nocar");
			lastNoCar = Time::Now;
		}
		sleep(S_SendIntervalMs);
	}
}

void Update(float dt)
{
	Grade::Update(dt); // dt is in milliseconds
}

void OnSettingsChanged()
{
	Link::Close(); // reconnect with the new host/port on the next loop
}

void OnDisabled()
{
	Link::Close();
}

void OnDestroyed()
{
	Link::Close();
}

void RenderMenu()
{
	if (UI::MenuItem("TmZwift grade", "", S_ShowWindow)) {
		S_ShowWindow = !S_ShowWindow;
	}
}

void RenderInterface()
{
	if (!S_ShowWindow) {
		return;
	}
	if (UI::Begin("TmZwift grade", S_ShowWindow)) {
		UI::Text("TmZwift app: " + Link::StateText());
		if (Link::LastError != "") {
			UI::Text("\\$888" + Link::LastError);
		}
		string car = "none (menu / loading)";
		if (Grade::HasCar) {
			car = Grade::OnGround ? "on the ground" : "airborne (holding grade)";
		}
		UI::Text("Car: " + car);
		UI::Text("Grade now: " + Text::Format("%.1f", double(Grade::Raw)) + " %");
		UI::Text("Grade sent: " + Text::Format("%.1f", double(Grade::Smoothed)) + " %");
		UI::Text("\\$888Last message: " + Link::LastSent);
	}
	UI::End();
}
