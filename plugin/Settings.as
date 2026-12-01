// Settings appear under Openplanet > Settings > TmZwift Grade.

[Setting category="Connection" name="Enabled" description="Send the road grade to the TmZwift app."]
bool S_Enabled = true;

[Setting category="Connection" name="Host" description="Where the TmZwift app runs. Leave as 127.0.0.1 when it's on this PC."]
string S_Host = "127.0.0.1";

[Setting category="Connection" name="Port" min=1 max=65535 description="Must match the port in the TmZwift app."]
int S_Port = 47821;

[Setting category="Connection" name="Send interval (ms)" min=20 max=1000]
int S_SendIntervalMs = 100;

[Setting category="Grade" name="Use direction of travel" description="On: grade from where the car is moving (ignores the nose pitching under braking/landing). Off: grade from the car's pitch."]
bool S_UseVelocity = true;

[Setting category="Grade" name="Min. speed for direction of travel (km/h)" min=0 max=100 description="Below this speed the car's pitch is used instead (direction of travel is unreliable when nearly stopped)."]
float S_MinSpeedKmh = 10.0f;

[Setting category="Grade" name="Smoothing (seconds)" min=0 max=3 description="Higher = calmer grade changes. 0 = raw."]
float S_SmoothingSeconds = 0.5f;

[Setting category="Grade" name="Maximum grade (%)" min=1 max=100 description="Grades are clamped to +/- this (loops and wall rides would otherwise be huge)."]
float S_MaxGrade = 25.0f;

[Setting hidden]
bool S_ShowWindow = true;
