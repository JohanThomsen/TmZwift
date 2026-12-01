// TCP connection to the TmZwift app (which listens on S_Host:S_Port).
//
// Protocol: UTF-8 text lines ending in "\n", plugin -> app only:
//   hello tmzwift-grade 1     once after connecting
//   grade <percent>           e.g. "grade 3.25" (always '.' as decimal separator)
//   nocar                     no car to read (menus, loading), sent about once a second
//
// Note: Net::Socket::Write(string) length-prefixes strings, so text goes through a MemoryBuffer.

namespace Link
{
	enum State { Disconnected, Connecting, Connected }

	State Current = State::Disconnected;
	string LastError = "";
	string LastSent = "";
	Net::Socket@ g_socket = null;

	bool Connect()
	{
		Close();
		Current = State::Connecting;
		@g_socket = Net::Socket();
		if (!g_socket.Connect(S_Host, uint16(S_Port))) {
			Fail("Could not create a socket for " + S_Host + ":" + S_Port);
			return false;
		}

		uint64 deadline = Time::Now + 2000;
		while (!g_socket.IsReady() && Time::Now < deadline) {
			yield();
		}
		if (!g_socket.IsReady()) {
			Fail("TmZwift app not reachable on " + S_Host + ":" + S_Port + " (is it running?)");
			return false;
		}

		Current = State::Connected;
		LastError = "";
		trace("Connected to TmZwift on " + S_Host + ":" + S_Port);
		return SendLine("hello tmzwift-grade 1");
	}

	bool SendLine(const string &in line)
	{
		if (g_socket is null) {
			return false;
		}
		auto buf = MemoryBuffer();
		buf.Write(line + "\n");
		buf.Seek(0);
		if (!g_socket.Write(buf, buf.GetSize())) {
			Fail("Connection to TmZwift lost");
			return false;
		}
		LastSent = line;
		return true;
	}

	void Fail(const string &in why)
	{
		if (why != LastError) {
			warn(why); // only log when the reason changes, not on every retry
		}
		LastError = why;
		Close();
	}

	void Close()
	{
		if (g_socket !is null) {
			g_socket.Close();
			@g_socket = null;
		}
		Current = State::Disconnected;
	}

	string StateText()
	{
		switch (Current) {
			case State::Connected: return "\\$0f0connected";
			case State::Connecting: return "\\$ff0connecting...";
		}
		return "\\$f80not connected";
	}
}
